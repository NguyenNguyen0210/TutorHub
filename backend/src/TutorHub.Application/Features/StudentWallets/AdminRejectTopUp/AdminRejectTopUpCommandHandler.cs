using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.StudentWallets.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.StudentWallets.AdminRejectTopUp;

public class AdminRejectTopUpCommandHandler : IRequestHandler<AdminRejectTopUpCommand, TopUpRequestDto>
{
    private readonly NotificationService _notifications;
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IClock _clock;
    private readonly IAuditLogService _auditLogService;
    private readonly ITransactionLock _transactionLock;

    public AdminRejectTopUpCommandHandler(
        NotificationService notifications,
        IAppDbContext context,
        ICurrentUserService currentUserService,
        IClock clock,
        IAuditLogService auditLogService,
        ITransactionLock transactionLock)
    {
        _notifications = notifications;
        _context = context;
        _currentUserService = currentUserService;
        _clock = clock;
        _auditLogService = auditLogService;
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
    }

    public async Task<TopUpRequestDto> Handle(AdminRejectTopUpCommand request, CancellationToken cancellationToken)
    {
        var adminId = _currentUserService.UserIdOrThrow();

        await using var tx = await _transactionLock.BeginTransactionAsync(_context, cancellationToken);
        try
        {
            await _transactionLock.LockRowAsync(
                _context,
                $"SELECT 1 FROM \"TopUpRequests\" WHERE \"Id\" = {request.TopUpRequestId} FOR UPDATE",
                cancellationToken);

            var topUp = await _context.TopUpRequests
                .FirstOrDefaultAsync(r => r.Id == request.TopUpRequestId, cancellationToken);

            if (topUp == null)
            {
                throw new NotFoundException(nameof(TopUpRequest), request.TopUpRequestId);
            }

            if (topUp.Status != TopUpRequestStatus.Pending)
            {
                throw new BadRequestException($"Cannot reject top-up request in '{topUp.Status}' status. Must be Pending.");
            }
            if (topUp.IsGatewayTopUp)
                throw new BadRequestException("Trạng thái yêu cầu VNPAY được cập nhật từ kết quả xác thực của cổng thanh toán.");

            topUp.Wallet = await _context.Wallets.FirstAsync(w => w.Id == topUp.WalletId, cancellationToken);

            var now = _clock.UtcNow;
            var trimmedReason = request.Reason.Trim();
            topUp.Reject(adminId, trimmedReason, now);

            await _auditLogService.LogAsync(
                action: "TOPUP_REJECTED",
                entityName: nameof(TopUpRequest),
                entityId: topUp.Id.ToString(),
                userId: adminId,
                oldValues: new { Status = TopUpRequestStatus.Pending.ToString() },
                newValues: new { Status = topUp.Status.ToString(), topUp.TransferReference, Reason = trimmedReason },
                cancellationToken: cancellationToken);

            var messages = await _notifications.CreateAsync(new StudentTopUpRejectedNotice(
                topUp.Id,
                topUp.Wallet.StudentProfileId ?? Guid.Empty,
                topUp.Wallet.UserId != Guid.Empty ? topUp.Wallet.UserId : (topUp.Wallet.StudentProfile?.UserId ?? Guid.Empty),
                trimmedReason,
                adminId) { OccurredAt = now }, cancellationToken);

            await _context.SaveChangesAsync(cancellationToken);
            if (tx is not null) await tx.CommitAsync(cancellationToken);
            await _notifications.SendAsync(messages, cancellationToken);

            return new TopUpRequestDto
            {
                Id = topUp.Id,
                StudentWalletId = topUp.WalletId,
                Amount = topUp.Amount,
                TransferReference = topUp.TransferReference,
                Status = topUp.Status,
                RequestedAt = topUp.RequestedAt,
                ProcessedAt = topUp.ProcessedAt,
                RejectionReason = topUp.RejectionReason,
                AdminNote = topUp.AdminNote
            };
        }
        catch
        {
            if (tx is not null) await tx.RollbackAsync(cancellationToken);
            throw;
        }
    }
}
