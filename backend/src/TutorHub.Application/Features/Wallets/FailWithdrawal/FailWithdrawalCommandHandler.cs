using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Wallets.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Wallets.FailWithdrawal;

public class FailWithdrawalCommandHandler : IRequestHandler<FailWithdrawalCommand, WithdrawalDto>
{
    private readonly NotificationService _notifications;
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IAuditLogService _auditLogService;
    private readonly ICurrentUserService _currentUserService;
    private readonly ITransactionLock _transactionLock;

    public FailWithdrawalCommandHandler(
        NotificationService notifications,
        IAppDbContext context,
        IClock clock,
        IAuditLogService auditLogService,
        ICurrentUserService currentUserService,
        ITransactionLock transactionLock)
    {
        _notifications = notifications;
        _context = context;
        _clock = clock;
        _auditLogService = auditLogService;
        _currentUserService = currentUserService;
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
    }

    public async Task<WithdrawalDto> Handle(FailWithdrawalCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var admin = await _context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (admin == null)
        {
            throw new UnauthorizedException("Admin user not found.");
        }

        await using var tx = await _transactionLock.BeginTransactionAsync(_context, cancellationToken);
        try
        {
            // Strict lock order: Withdrawal -> Wallet. Load Withdrawal only after acquiring FOR UPDATE.
            await _transactionLock.LockRowAsync(
                _context,
                $"SELECT 1 FROM \"Withdrawals\" WHERE \"Id\" = {request.WithdrawalId} FOR UPDATE",
                cancellationToken);

            var withdrawal = await _context.Withdrawals
                .Include(w => w.ProcessingStartedByAdmin)
                .FirstOrDefaultAsync(w => w.Id == request.WithdrawalId, cancellationToken);

            if (withdrawal == null)
            {
                throw new NotFoundException("Withdrawal", request.WithdrawalId);
            }

            if (withdrawal.Status != WithdrawalStatus.Processing)
            {
                throw new ConflictException(
                    $"Cannot fail withdrawal in '{withdrawal.Status}' status. Must be in Processing status.");
            }

            if (withdrawal.ProcessingStartedByAdminId.HasValue && withdrawal.ProcessingStartedByAdminId.Value != userId)
            {
                throw new ConflictException("This withdrawal is currently being processed by another administrator.");
            }

            await _transactionLock.LockRowAsync(
                _context,
                $"SELECT 1 FROM \"Wallets\" WHERE \"Id\" = {withdrawal.WalletId} FOR UPDATE",
                cancellationToken);

            var wallet = await _context.Wallets
                .Include(w => w.User)
                .FirstOrDefaultAsync(w => w.Id == withdrawal.WalletId, cancellationToken)
                ?? throw new NotFoundException("Wallet", withdrawal.WalletId);

            if (request.ExpectedOwnerRole == UserRole.Student && !wallet.StudentProfileId.HasValue)
            {
                throw new ConflictException("This withdrawal does not belong to a student wallet.");
            }

            var now = _clock.UtcNow;
            var trimmedReason = request.Reason.Trim();

            withdrawal.Wallet = wallet;
            withdrawal.Fail(trimmedReason, userId, now);

            // Unified ledger type (WithdrawalFailedAdjustmentCredit) + WithdrawalId for both Tutor and Student
            var adjustmentEntry = wallet.ReleaseWithdrawal(
                withdrawal.Amount,
                now,
                new WalletLedgerEntry(
                    WalletTransactionType.WithdrawalFailedAdjustmentCredit,
                    ReferenceType: "Withdrawal",
                    ReferenceId: withdrawal.Id,
                    Description: $"Refund for failed withdrawal #{withdrawal.Id}",
                    Reason: trimmedReason,
                    CreatedByUserId: admin.Id,
                    WithdrawalId: withdrawal.Id));

            _context.WalletTransactions.Add(adjustmentEntry);

            var ownerUserId = wallet.UserId != Guid.Empty
                ? wallet.UserId
                : (wallet.TutorProfile?.UserId ?? wallet.StudentProfile?.UserId ?? Guid.Empty);
            var isStudentWallet = wallet.StudentProfileId.HasValue &&
                (wallet.User?.Role == UserRole.Student || !wallet.TutorProfileId.HasValue);

            IReadOnlyList<NotificationMessage> messages;
            if (isStudentWallet)
            {
                messages = await _notifications.CreateAsync(new StudentWithdrawalFailedNotice(
                    withdrawal.Id,
                    wallet.StudentProfileId!.Value,
                    ownerUserId,
                    new MoneyDto(withdrawal.Amount, "VND"),
                    withdrawal.FailureReason!,
                    userId) { OccurredAt = now }, cancellationToken);
            }
            else
            {
                messages = await _notifications.CreateAsync(new WithdrawalFailedNotice(
                    withdrawal.Id,
                    wallet.TutorProfileId ?? Guid.Empty,
                    ownerUserId,
                    new MoneyDto(withdrawal.Amount),
                    withdrawal.FailureReason!), cancellationToken);
            }

            await _auditLogService.LogAsync(
                action: "WithdrawalFailed",
                entityName: "Withdrawal",
                entityId: withdrawal.Id.ToString(),
                userId: userId,
                oldValues: new { Status = WithdrawalStatus.Processing.ToString() },
                newValues: new { Status = withdrawal.Status.ToString(), withdrawal.FailureReason },
                cancellationToken: cancellationToken);

            await _context.SaveChangesAsync(cancellationToken);
            if (tx is not null) await tx.CommitAsync(cancellationToken);
            await _notifications.SendAsync(messages, cancellationToken);

            return new WithdrawalDto(
                Id: withdrawal.Id,
                WalletId: withdrawal.WalletId,
                TutorProfileId: wallet.TutorProfileId,
                TutorName: wallet.User?.FullName ?? wallet.TutorProfile?.User?.FullName ?? string.Empty,
                TutorEmail: wallet.User?.Email ?? wallet.TutorProfile?.User?.Email ?? string.Empty,
                Amount: withdrawal.Amount,
                Status: withdrawal.Status,
                BankName: withdrawal.BankName,
                BankCode: withdrawal.BankCode,
                AccountNumber: withdrawal.AccountNumber,
                AccountHolderName: withdrawal.AccountHolderName,
                Note: withdrawal.Note,
                RequestedAt: withdrawal.RequestedAt,
                ProcessingStartedAt: withdrawal.ProcessingStartedAt,
                ProcessingStartedByAdminId: withdrawal.ProcessingStartedByAdminId,
                ProcessingStartedByAdminName: withdrawal.ProcessingStartedByAdmin?.FullName,
                ProcessedAt: withdrawal.ProcessedAt,
                ProcessedByAdminId: withdrawal.ProcessedByAdminId,
                ProcessedByAdminName: admin.FullName,
                FailureReason: withdrawal.FailureReason
            );
        }
        catch
        {
            if (tx is not null) await tx.RollbackAsync(cancellationToken);
            throw;
        }
    }
}
