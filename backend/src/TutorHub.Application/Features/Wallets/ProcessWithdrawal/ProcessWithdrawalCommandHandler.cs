using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Wallets.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Wallets.ProcessWithdrawal;

public class ProcessWithdrawalCommandHandler : IRequestHandler<ProcessWithdrawalCommand, WithdrawalDto>
{
    private readonly IAppDbContext _context;
    private readonly IAuditLogService _auditLogService;
    private readonly ICurrentUserService _currentUserService;
    private readonly IClock _clock;
    private readonly ITransactionLock _transactionLock;

    public ProcessWithdrawalCommandHandler(
        IAppDbContext context,
        IAuditLogService auditLogService,
        ICurrentUserService currentUserService,
        IClock clock,
        ITransactionLock transactionLock)
    {
        _context = context;
        _auditLogService = auditLogService;
        _currentUserService = currentUserService;
        _clock = clock;
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
    }

    public async Task<WithdrawalDto> Handle(ProcessWithdrawalCommand request, CancellationToken cancellationToken)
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
            await _transactionLock.LockRowAsync(
                _context,
                $"SELECT 1 FROM \"Withdrawals\" WHERE \"Id\" = {request.WithdrawalId} FOR UPDATE",
                cancellationToken);

            var withdrawal = await _context.Withdrawals
                .Include(w => w.Wallet).ThenInclude(wall => wall.User)
                .Include(w => w.ProcessedByAdmin)
                .FirstOrDefaultAsync(w => w.Id == request.WithdrawalId, cancellationToken);

            if (withdrawal == null)
            {
                throw new NotFoundException("Withdrawal", request.WithdrawalId);
            }

            if (request.ExpectedOwnerRole == UserRole.Student && !withdrawal.Wallet.StudentProfileId.HasValue)
            {
                throw new ConflictException("This withdrawal does not belong to a student wallet.");
            }

            if (withdrawal.Status != WithdrawalStatus.Pending)
            {
                throw new ConflictException(
                    $"Cannot mark withdrawal as Processing from '{withdrawal.Status}' status. Must be in Pending status.");
            }

            var now = _clock.UtcNow;
            withdrawal.MarkProcessing(userId, now);

            await _auditLogService.LogAsync(
                action: "WithdrawalProcessingStarted",
                entityName: "Withdrawal",
                entityId: withdrawal.Id.ToString(),
                userId: userId,
                oldValues: new { Status = WithdrawalStatus.Pending.ToString() },
                newValues: new { Status = withdrawal.Status.ToString(), ProcessingStartedByAdminId = userId },
                cancellationToken: cancellationToken);

            await _context.SaveChangesAsync(cancellationToken);
            if (tx is not null) await tx.CommitAsync(cancellationToken);

            return new WithdrawalDto(
                Id: withdrawal.Id,
                WalletId: withdrawal.WalletId,
                TutorProfileId: withdrawal.Wallet.TutorProfileId,
                TutorName: withdrawal.Wallet.User?.FullName ?? withdrawal.Wallet.TutorProfile?.User?.FullName ?? string.Empty,
                TutorEmail: withdrawal.Wallet.User?.Email ?? withdrawal.Wallet.TutorProfile?.User?.Email ?? string.Empty,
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
                ProcessingStartedByAdminName: admin.FullName,
                ProcessedAt: withdrawal.ProcessedAt,
                ProcessedByAdminId: withdrawal.ProcessedByAdminId,
                ProcessedByAdminName: withdrawal.ProcessedByAdmin?.FullName,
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
