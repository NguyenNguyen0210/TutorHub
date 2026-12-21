using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Notifications;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Disputes.AdminProcessRefundCallback;

public class AdminProcessRefundCallbackCommandHandler : IRequestHandler<AdminProcessRefundCallbackCommand, RefundCallbackResultDto>
{
    private readonly NotificationService _notifications;
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IAuditLogService _auditLogService;
    private readonly ICurrentUserService _currentUserService;

    public AdminProcessRefundCallbackCommandHandler(
        NotificationService notifications,
        IAppDbContext context,
        IClock clock,
        IAuditLogService auditLogService,
        ICurrentUserService currentUserService)
    {
        _notifications = notifications;
        _context = context;
        _clock = clock;
        _auditLogService = auditLogService;
        _currentUserService = currentUserService;
    }

    public async Task<RefundCallbackResultDto> Handle(AdminProcessRefundCallbackCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        await using var tx = await _context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var refundTx = await _context.Transactions
                .FromSqlInterpolated($"SELECT * FROM \"Transactions\" WHERE \"Id\" = {request.RefundTransactionId} FOR UPDATE")
                .FirstOrDefaultAsync(cancellationToken);

            if (refundTx == null)
            {
                throw new NotFoundException(nameof(Transaction), request.RefundTransactionId);
            }

            if (refundTx.Type != TransactionType.StudentRefund)
            {
                throw new BadRequestException("Transaction is not a StudentRefund.");
            }

            if (refundTx.Status == TransactionStatus.Succeeded)
            {
                throw new ConflictException("Refund has already settled successfully.");
            }

            if (!refundTx.SettlementRequired || refundTx.Status is not (TransactionStatus.Pending or TransactionStatus.Failed))
            {
                throw new ConflictException("Khoản hoàn tiền này không cần đối soát ngoài hệ thống.");
            }

            if (refundTx.Status == TransactionStatus.Failed && request.Outcome == TransactionStatus.Failed)
            {
                return new RefundCallbackResultDto
                {
                    TransactionId = refundTx.Id,
                    Status = refundTx.Status,
                    SettlementRequired = refundTx.SettlementRequired,
                    Message = "External refund settlement remains failed; administrative settlement intervention required."
                };
            }

            var now = _clock.UtcNow;
            var oldStatus = refundTx.Status;

            Dispute? dispute = null;
            if (refundTx.DisputeId.HasValue)
            {
                // Protected by Dispute xmin optimistic concurrency (DbUpdateConcurrencyException -> 409).
                dispute = await _context.Disputes
                    .FirstOrDefaultAsync(d => d.Id == refundTx.DisputeId.Value, cancellationToken);
            }

            var booking = await _context.Bookings
                .Include(b => b.Enrollment)
                .Include(b => b.StudentProfile)
                .FirstOrDefaultAsync(b => b.Id == refundTx.BookingId, cancellationToken);

            var enrollmentId = booking?.Enrollment?.Id ?? Guid.Empty;
            // Notifications must target the student's UserId, not the StudentProfile Id.
            var studentUserId = booking?.StudentProfile?.UserId ?? Guid.Empty;

            IReadOnlyList<NotificationMessage> messages;
            if (request.Outcome == TransactionStatus.Succeeded)
            {
                refundTx.Status = TransactionStatus.Succeeded;
                refundTx.RefundedAt = now;
                refundTx.SettlementRequired = false;
                if (!string.IsNullOrWhiteSpace(request.ProviderReference))
                {
                    // Store provider settlement reference separately so internal PaymentGatewayRef
                    // linkages (such as LateIpnRefund-{paymentId}) remain intact.
                    refundTx.ExternalSettlementRef = request.ProviderReference.Trim();
                }

                // If a linked Dispute was waiting in RequiresAdminRefundSettlement, resolve it once
                // no other outstanding external refund obligations remain for that dispute.
                if (dispute != null && dispute.Status == DisputeStatus.RequiresAdminRefundSettlement)
                {
                    var hasOtherPendingSettlements = await _context.Transactions
                        .AsNoTracking()
                        .AnyAsync(
                            t => t.DisputeId == dispute.Id
                                 && t.Id != refundTx.Id
                                 && t.Type == TransactionType.StudentRefund
                                 && t.SettlementRequired,
                            cancellationToken);

                    if (!hasOtherPendingSettlements)
                    {
                        dispute.CompleteAdminRefundSettlement(now);
                    }
                }

                messages = await _notifications.CreateAsync(new RefundCompletedNotice(
                    enrollmentId,
                    studentUserId,
                    new MoneyDto(refundTx.Amount),
                    refundTx.Id) { BookingId = refundTx.BookingId }, cancellationToken);
            }
            else
            {
                // TransactionStatus.Failed: keep Transaction.Description intact (varchar(500));
                // full FailureReason (up to 1000 chars) is preserved in AuditLog below.
                refundTx.Status = TransactionStatus.Failed;
                refundTx.SettlementRequired = true;

                if (dispute != null)
                {
                    dispute.MarkRequiresAdminRefundSettlement(request.FailureReason ?? "External settlement provider failed.", now);
                }

                messages = await _notifications.CreateAsync(new RefundFailedNotice(
                    enrollmentId,
                    studentUserId,
                    new MoneyDto(refundTx.Amount),
                    refundTx.Id,
                    request.FailureReason ?? "External refund settlement failed") { BookingId = refundTx.BookingId }, cancellationToken);
            }

            await _auditLogService.LogAsync(
                action: request.Outcome == TransactionStatus.Succeeded ? "RefundSettlementSucceeded" : "RefundSettlementFailed",
                entityName: "Transaction",
                entityId: refundTx.Id.ToString(),
                userId: userId,
                oldValues: new { Status = oldStatus.ToString() },
                newValues: new { Status = refundTx.Status.ToString(), SettlementRequired = refundTx.SettlementRequired, Reason = request.FailureReason, ProviderReference = request.ProviderReference },
                cancellationToken: cancellationToken);

            // Failed refunds with an outstanding settlement obligation may be
            // completed on retry; both AppDbContext and PostgreSQL trigger permit only that transition.
            await _context.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            await _notifications.SendAsync(messages, cancellationToken);

            return new RefundCallbackResultDto
            {
                TransactionId = refundTx.Id,
                Status = refundTx.Status,
                SettlementRequired = refundTx.SettlementRequired,
                DisputeStatus = dispute?.Status.ToString(),
                Message = request.Outcome == TransactionStatus.Succeeded
                    ? "External refund settled successfully."
                    : "External refund settlement marked as failed; administrative settlement intervention required."
            };
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None);
            throw;
        }
    }
}
