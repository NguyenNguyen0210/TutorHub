using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Wallets.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Wallets.CompleteWithdrawal;

public class CompleteWithdrawalCommandHandler : IRequestHandler<CompleteWithdrawalCommand, WithdrawalDto>
{
    private readonly NotificationService _notifications;
    private readonly IAppDbContext _context;
    private readonly IAuditLogService _auditLogService;
    private readonly ICurrentUserService _currentUserService;
    private readonly IClock _clock;

    public CompleteWithdrawalCommandHandler(
        NotificationService notifications,
        IAppDbContext context,
        IAuditLogService auditLogService,
        ICurrentUserService currentUserService,
        IClock clock)
    {
        _notifications = notifications;
        _context = context;
        _auditLogService = auditLogService;
        _currentUserService = currentUserService;
        _clock = clock;
    }

    public async Task<WithdrawalDto> Handle(CompleteWithdrawalCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var admin = await _context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (admin == null)
        {
            throw new UnauthorizedException("Admin user not found.");
        }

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
                $"Cannot complete withdrawal in '{withdrawal.Status}' status. Must be in Processing status.");
        }

        if (withdrawal.ProcessingStartedByAdminId.HasValue && withdrawal.ProcessingStartedByAdminId.Value != userId)
        {
            throw new ConflictException("This withdrawal is currently being processed by another administrator.");
        }

        var wallet = await _context.Wallets
            .Include(w => w.User)
            .FirstOrDefaultAsync(w => w.Id == withdrawal.WalletId, cancellationToken)
            ?? throw new NotFoundException("Wallet", withdrawal.WalletId);

        if (request.ExpectedOwnerRole == UserRole.Student && !wallet.StudentProfileId.HasValue)
        {
            throw new ConflictException("This withdrawal does not belong to a student wallet.");
        }

        var now = _clock.UtcNow;
        var bankTransferReference = request.BankTransferReference?.Trim();
        var reconciliationNote = request.ReconciliationNote?.Trim();

        var settlementLedger = wallet.CompleteWithdrawal(
            withdrawal.Amount,
            now,
            new WalletLedgerEntry(
                WalletTransactionType.WithdrawalSuccessSettlement,
                ReferenceType: "Withdrawal",
                ReferenceId: withdrawal.Id,
                Description: $"Completed withdrawal #{withdrawal.Id}",
                CreatedByUserId: userId,
                WithdrawalId: withdrawal.Id));
        _context.WalletTransactions.Add(settlementLedger);

        withdrawal.Wallet = wallet;
        withdrawal.Complete(userId, now);

        await _auditLogService.LogAsync(
            action: "WithdrawalCompleted",
            entityName: "Withdrawal",
            entityId: withdrawal.Id.ToString(),
            userId: userId,
            oldValues: new { Status = WithdrawalStatus.Processing.ToString() },
            newValues: new
            {
                Status = withdrawal.Status.ToString(),
                BankTransferReference = bankTransferReference,
                ReconciliationNote = reconciliationNote
            },
            cancellationToken: cancellationToken);

        var ownerUserId = wallet.UserId != Guid.Empty
            ? wallet.UserId
            : (wallet.TutorProfile?.UserId ?? wallet.StudentProfile?.UserId ?? Guid.Empty);
        var isStudentWallet = wallet.StudentProfileId.HasValue &&
            (wallet.User?.Role == UserRole.Student || !wallet.TutorProfileId.HasValue);

        IReadOnlyList<NotificationMessage> messages;
        if (isStudentWallet)
        {
            messages = await _notifications.CreateAsync(new StudentWithdrawalCompletedNotice(
                withdrawal.Id,
                wallet.StudentProfileId!.Value,
                ownerUserId,
                new MoneyDto(withdrawal.Amount, "VND"),
                userId) { OccurredAt = now }, cancellationToken);
        }
        else
        {
            messages = await _notifications.CreateAsync(new WithdrawalCompletedNotice(
                withdrawal.Id,
                wallet.TutorProfileId ?? Guid.Empty,
                ownerUserId,
                new MoneyDto(withdrawal.Amount)), cancellationToken);
        }

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("This withdrawal was already modified concurrently. Please refresh and try again.");
        }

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
        )
        {
            BankTransferReference = bankTransferReference,
            ReconciliationNote = reconciliationNote
        };
    }
}
