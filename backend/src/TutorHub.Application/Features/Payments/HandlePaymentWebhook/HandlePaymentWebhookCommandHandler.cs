using System.Data;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Notifications;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Payments.HandlePaymentWebhook;

public class HandlePaymentWebhookCommandHandler : IRequestHandler<HandlePaymentWebhookCommand, PaymentWebhookAck>
{
    private readonly NotificationService _notifications;
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IPaymentGateway _paymentGateway;
    private readonly IEnrollmentActivationService _activationService;
    private readonly IAuditLogService _auditLogService;
    private readonly ILogger<HandlePaymentWebhookCommandHandler> _logger;

    public HandlePaymentWebhookCommandHandler(
        NotificationService notifications,
        IAppDbContext context,
        IClock clock,
        IPaymentGateway paymentGateway,
        IEnrollmentActivationService activationService,
        IAuditLogService auditLogService,
        ILogger<HandlePaymentWebhookCommandHandler> logger)
    {
        _notifications = notifications;
        _context = context;
        _clock = clock;
        _paymentGateway = paymentGateway;
        _activationService = activationService;
        _auditLogService = auditLogService;
        _logger = logger;
    }

    public async Task<PaymentWebhookAck> Handle(HandlePaymentWebhookCommand request, CancellationToken cancellationToken)
    {
        var parsed = _paymentGateway.VerifyAndParseCallback(request.Parameters);

        if (!parsed.IsVerified)
        {
            _logger.LogWarning("Payment webhook rejected: {Error}.", parsed.Error);
            return _paymentGateway.BuildAcknowledgement(parsed.Error == PaymentCallbackError.InvalidSignature
                ? PaymentWebhookOutcome.InvalidSignature
                : PaymentWebhookOutcome.InvalidRequest);
        }

        var txnRef = parsed.MerchantReference!;
        _logger.LogInformation("Payment webhook verified | GatewaySuccess={Success}", parsed.IsSuccessful);

        if (txnRef.StartsWith("TOPUP", StringComparison.OrdinalIgnoreCase))
        {
            return await HandleTopUpWebhookAsync(parsed, cancellationToken);
        }

        return await HandleBookingWebhookAsync(parsed, cancellationToken);
    }

    private async Task<PaymentWebhookAck> HandleBookingWebhookAsync(PaymentCallbackResult parsed, CancellationToken cancellationToken)
    {
        var txnRef = parsed.MerchantReference!;
        var transactionNo = parsed.ProviderTransactionId;
        var amount = parsed.Amount;
        var capturedGatewayRef = $"{txnRef}|{transactionNo}";

        await using var dbTx = await _context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        var transactionRef = await _context.Transactions
            .AsNoTracking()
            .Where(t => t.Type == TransactionType.BookingPayment
                && (t.PaymentGatewayRef == txnRef || t.PaymentGatewayRef == capturedGatewayRef))
            .OrderByDescending(t => t.PaymentGatewayRef == capturedGatewayRef)
            .Select(t => new { t.Id, t.BookingId })
            .FirstOrDefaultAsync(cancellationToken);

        if (transactionRef == null)
        {
            _logger.LogWarning("Payment webhook: Order not found for TxnRef={TxnRef}", txnRef);
            return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.NotFound);
        }

        // Every payment path (VNPay webhook, wallet payment, cancellation) locks the Booking row first.
        // Because HandleBookingWebhookAsync is the sole writer that mutates an existing BookingPayment row,
        // locking the parent Booking serializes all same-attempt and multi-attempt races without a second
        // FOR UPDATE on Transactions.
        await _context.Bookings
            .FromSqlInterpolated($"SELECT * FROM \"Bookings\" WHERE \"Id\" = {transactionRef.BookingId} FOR UPDATE")
            .AsNoTracking()
            .FirstAsync(cancellationToken);

        var transaction = await _context.Transactions
            .Include(t => t.Booking).ThenInclude(b => b.StudentProfile).ThenInclude(s => s.User)
            .Include(t => t.Booking).ThenInclude(b => b.TutorProfile).ThenInclude(t => t.User)
            .FirstOrDefaultAsync(t => t.Id == transactionRef.Id, cancellationToken);

        if (transaction == null)
        {
            _logger.LogWarning("Payment webhook: Order not found for TxnRef={TxnRef}", txnRef);
            return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.NotFound);
        }

        if (transaction.Amount != amount)
        {
            _logger.LogWarning("Payment webhook: Amount mismatch. Expected={Expected}, Received={Received}", transaction.Amount, amount);
            return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.InvalidAmount);
        }

        // Post-lock idempotency guard: if a concurrent webhook already captured this exact
        // gateway reference (including via the legacy Failed-attempt append path), acknowledge Duplicate.
        if (parsed.IsSuccessful && await IsPaymentCapturedAsync(transaction.BookingId, capturedGatewayRef, cancellationToken))
        {
            await dbTx.CommitAsync(cancellationToken);
            _logger.LogInformation("Payment webhook {Outcome} | BookingId={BookingId} TransactionId={TransactionId}",
                "DuplicateIgnored", transaction.BookingId, transaction.Id);
            return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.Duplicate);
        }

        if (parsed.IsSuccessful && transaction.Status == TransactionStatus.Failed)
        {
            // Older timeout runs may have marked the original attempt Failed.
            // Preserve that immutable row and append the captured payment.
            var captured = new Transaction
            {
                Id = Guid.NewGuid(),
                BookingId = transaction.BookingId,
                Booking = transaction.Booking,
                Type = TransactionType.BookingPayment,
                Status = TransactionStatus.Pending,
                Amount = transaction.Amount,
                PaymentGatewayRef = capturedGatewayRef,
                CreatedAt = _clock.UtcNow
            };
            _context.Transactions.Add(captured);
            transaction = captured;
        }

        if (transaction.Booking.Status != BookingStatus.Holding)
        {
            return await HandleNonHoldingBookingAsync(
                transaction, txnRef, capturedGatewayRef, transactionNo, parsed.GatewayResponseCode, parsed.IsSuccessful, dbTx, cancellationToken);
        }

        return await HandleHoldingBookingPaymentAsync(
            transaction, txnRef, capturedGatewayRef, transactionNo, parsed.GatewayResponseCode, parsed.IsSuccessful, dbTx, cancellationToken);
    }

    private async Task<PaymentWebhookAck> HandleHoldingBookingPaymentAsync(
        Transaction transaction,
        string txnRef,
        string capturedGatewayRef,
        string? transactionNo,
        string? gatewayResponseCode,
        bool isSuccessful,
        IDbContextTransaction dbTx,
        CancellationToken cancellationToken)
    {
        if (!isSuccessful)
        {
            _logger.LogInformation("Payment webhook: Payment reported unsuccessful for TxnRef={TxnRef}", txnRef);

            // FR-PAY-004 traceability: the attempt stays Pending so a later successful
            // callback for the same reference can still settle, but the decline itself
            // must be recorded. Audit log is the durable record (no schema change).
            await LogDeclinedAttemptAsync(transaction, gatewayResponseCode, transactionNo, transaction.Amount, cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);
            await dbTx.CommitAsync(cancellationToken);
            return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.Success);
        }

        var now = _clock.UtcNow;
        transaction.Status = TransactionStatus.Held;
        transaction.PaymentGatewayRef = capturedGatewayRef;

        transaction.Booking.MarkPaid(now);
        IReadOnlyList<NotificationMessage> messages;

        try
        {
            var activated = await _activationService.ActivateAsync(transaction.Booking, now, cancellationToken: cancellationToken);
            messages = await _notifications.CreateActivationAsync(transaction.Booking, activated, cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.EnrollmentsBookingIdIndex))
        {
            await dbTx.RollbackAsync(cancellationToken);
            if (await IsPaymentCapturedAsync(transaction.BookingId, capturedGatewayRef, cancellationToken))
            {
                _logger.LogInformation("Payment webhook: concurrent activation for Booking #{BookingId} with same payment; returning Duplicate.", transaction.BookingId);
                return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.Duplicate);
            }

            LogCapturedActivationFailure(ex, transaction, txnRef, transactionNo);
            throw;
        }
        catch (Exception ex)
        {
            await dbTx.RollbackAsync(CancellationToken.None);
            LogCapturedActivationFailure(ex, transaction, txnRef, transactionNo);
            throw;
        }

        await dbTx.CommitAsync(cancellationToken);
        await _notifications.SendAsync(messages, cancellationToken);

        _logger.LogInformation("Payment webhook {Outcome} | BookingId={BookingId} TransactionId={TransactionId} held",
            "Succeeded", transaction.BookingId, transaction.Id);

        return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.Success);
    }

    private async Task<PaymentWebhookAck> HandleNonHoldingBookingAsync(
        Transaction transaction,
        string txnRef,
        string capturedGatewayRef,
        string? transactionNo,
        string? gatewayResponseCode,
        bool isSuccessful,
        IDbContextTransaction dbTx,
        CancellationToken cancellationToken)
    {
        var booking = transaction.Booking;

        if (!isSuccessful)
        {
            await LogDeclinedAttemptAsync(transaction, gatewayResponseCode, transactionNo, transaction.Amount, cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);
            await dbTx.CommitAsync(cancellationToken);
            return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.Success);
        }

        var alreadyActivated = booking.Status == BookingStatus.Paid
            || await _context.Enrollments.AnyAsync(e => e.BookingId == booking.Id, cancellationToken);
        if (alreadyActivated && transaction.Status == TransactionStatus.Held)
        {
            _logger.LogInformation("Payment webhook: Order already processed. Current Status={Status}", booking.Status);
            await dbTx.CommitAsync(cancellationToken);
            return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.Duplicate);
        }

        var now = _clock.UtcNow;
        transaction.Status = TransactionStatus.Held;
        transaction.PaymentGatewayRef = capturedGatewayRef;

        if (booking.CanReactivateForPayment() && !alreadyActivated)
        {
            booking.ReactivateForPayment(now);
            IReadOnlyList<NotificationMessage> messages;

            try
            {
                var activated = await _activationService.ActivateAsync(booking, now, cancellationToken: cancellationToken);
                messages = await _notifications.CreateActivationAsync(booking, activated, cancellationToken);
                await _context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.EnrollmentsBookingIdIndex))
            {
                await dbTx.RollbackAsync(cancellationToken);
                if (await IsPaymentCapturedAsync(booking.Id, capturedGatewayRef, cancellationToken))
                {
                    return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.Duplicate);
                }

                LogCapturedActivationFailure(ex, transaction, txnRef, transactionNo);
                throw;
            }
            catch (Exception ex)
            {
                await dbTx.RollbackAsync(CancellationToken.None);
                LogCapturedActivationFailure(ex, transaction, txnRef, transactionNo);
                throw;
            }

            await dbTx.CommitAsync(cancellationToken);
            await _notifications.SendAsync(messages, cancellationToken);
            _logger.LogInformation("Payment webhook: late payment revived expired Booking #{BookingId}.", booking.Id);
            return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.Success);
        }

        return await RecordLateOrDuplicateRefundAsync(transaction, booking, alreadyActivated, now, dbTx, cancellationToken);
    }

    private void LogCapturedActivationFailure(
        Exception exception,
        Transaction transaction,
        string merchantReference,
        string? providerTransactionId)
    {
        var errorCode = ClassifyActivationErrorCode(exception);
        var providerRef = string.IsNullOrWhiteSpace(providerTransactionId) ? "none" : providerTransactionId;
        _logger.LogError(
            exception,
            "Payment webhook {Outcome} | Activation failed after gateway capture; rolled back for reconciliation | ErrorCode={ErrorCode} BookingId={BookingId} TransactionId={TransactionId} MerchantReference={MerchantReference} ProviderTransactionId={ProviderTransactionId}",
            "ManualReviewRequired",
            errorCode,
            transaction.BookingId,
            transaction.Id,
            merchantReference,
            providerRef);
    }

    private static string ClassifyActivationErrorCode(Exception exception) => exception switch
    {
        InvalidOperationException ioe when ioe.Message.Contains("does not belong to TutorProfile", StringComparison.Ordinal)
            => "TUTOR_WALLET_OWNERSHIP_MISMATCH",
        InvalidOperationException ioe when ioe.Message.Contains("Tutor wallet not found", StringComparison.Ordinal)
            => "TUTOR_WALLET_MISSING",
        InvalidOperationException ioe when ioe.Message.Contains("PlatformFee:Rate", StringComparison.Ordinal)
            => "PLATFORM_FEE_CONFIG_INVALID",
        _ => "ENROLLMENT_ACTIVATION_FAILED"
    };

    private async Task<PaymentWebhookAck> RecordLateOrDuplicateRefundAsync(
        Transaction transaction,
        Booking booking,
        bool alreadyActivated,
        DateTime now,
        IDbContextTransaction dbTx,
        CancellationToken cancellationToken)
    {
        var isDuplicatePayment = booking.Status == BookingStatus.Paid || alreadyActivated;
        var refundDescription = isDuplicatePayment
            ? "Duplicate payment for an already-paid booking; refund required."
            : "Late payment for a cancelled booking; refund required.";

        var refundTx = Transaction.CreateRefund(
            bookingId: booking.Id,
            sessionId: null,
            disputeId: null,
            originalPayout: null,
            amount: transaction.Amount,
            paymentGatewayRef: $"LateIpnRefund-{transaction.Id:N}",
            description: refundDescription,
            now: now);
        refundTx.SettlementRequired = true;
        _context.Transactions.Add(refundTx);

        var enrollmentId = await _context.Enrollments.AsNoTracking()
            .Where(e => e.BookingId == booking.Id)
            .Select(e => (Guid?)e.Id).FirstOrDefaultAsync(cancellationToken);
        var messages = await _notifications.CreateAsync(new RefundCreatedNotice(
            enrollmentId ?? Guid.Empty,
            booking.StudentProfile.UserId,
            new MoneyDto(transaction.Amount),
            refundTx.Id) { BookingId = booking.Id }, cancellationToken);

        await _auditLogService.LogAsync(
            action: "LateIpnRefundRequired",
            entityName: "Transaction",
            entityId: refundTx.Id.ToString(),
            userId: booking.StudentProfile.UserId,
            oldValues: new { BookingStatus = booking.Status.ToString() },
            newValues: new { RefundAmount = transaction.Amount, SettlementRequired = true, DuplicatePayment = isDuplicatePayment },
            cancellationToken: cancellationToken);

        await _context.SaveChangesAsync(cancellationToken);
        await dbTx.CommitAsync(cancellationToken);
        await _notifications.SendAsync(messages, cancellationToken);
        _logger.LogInformation("Payment webhook: captured payment on {BookingStatus} Booking #{BookingId} flagged for refund.",
            booking.Status, booking.Id);
        return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.Success);
    }

    private Task<bool> IsPaymentCapturedAsync(Guid bookingId, string capturedGatewayRef, CancellationToken cancellationToken)
    {
        return _context.Transactions
            .AsNoTracking()
            .AnyAsync(t => t.BookingId == bookingId
                && t.Type == TransactionType.BookingPayment
                && t.PaymentGatewayRef == capturedGatewayRef
                && t.Status == TransactionStatus.Held, cancellationToken);
    }

    /// <summary>
    /// Records a declined payment attempt without moving money or changing the
    /// attempt's status. Kept separate from the settlement paths so the
    /// "attempt stays Pending until a verified success arrives" invariant is
    /// unchanged (see PaymentWebhookFailureTests).
    /// </summary>
    private Task LogDeclinedAttemptAsync(
        Transaction transaction,
        string? gatewayResponseCode,
        string? transactionNo,
        decimal amount,
        CancellationToken cancellationToken)
    {
        return _auditLogService.LogAsync(
            action: "PaymentAttemptDeclined",
            entityName: "Transaction",
            entityId: transaction.Id.ToString(),
            userId: transaction.Booking?.StudentProfile?.UserId,
            oldValues: new { Status = transaction.Status.ToString() },
            newValues: new
            {
                BookingId = transaction.BookingId,
                Amount = amount,
                GatewayResponseCode = gatewayResponseCode,
                ProviderTransactionId = transactionNo
            },
            cancellationToken: cancellationToken);
    }

    private async Task<PaymentWebhookAck> HandleTopUpWebhookAsync(PaymentCallbackResult parsed, CancellationToken cancellationToken)
    {
        var txnRef = parsed.MerchantReference!;
        var transactionNo = parsed.ProviderTransactionId ?? "N/A";
        var amount = parsed.Amount;

        await using var dbTx = await _context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        var topUp = await _context.TopUpRequests
            .FromSqlInterpolated($"SELECT * FROM \"TopUpRequests\" WHERE \"TransferReference\" = {txnRef} FOR UPDATE")
            .FirstOrDefaultAsync(cancellationToken);

        if (topUp == null)
        {
            _logger.LogWarning("Payment webhook: TopUpRequest not found for TxnRef={TxnRef}", txnRef);
            return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.NotFound);
        }

        if (topUp.Amount != amount)
        {
            _logger.LogWarning("Payment webhook: TopUp amount mismatch. Expected={Expected}, Received={Received}", topUp.Amount, amount);
            return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.InvalidAmount);
        }

        var now = _clock.UtcNow;

        // Already confirmed (Idempotency: VNPay code "02" Order already confirmed)
        if (topUp.Status == TopUpRequestStatus.Confirmed)
        {
            await dbTx.CommitAsync(cancellationToken);
            _logger.LogInformation("Payment webhook: TopUp {TopUpId} already confirmed. Returning Duplicate.", topUp.Id);
            return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.Duplicate);
        }

        if (!parsed.IsSuccessful)
        {
            if (topUp.Status == TopUpRequestStatus.Rejected)
            {
                await dbTx.CommitAsync(cancellationToken);
                _logger.LogInformation("Payment webhook: TopUp {TopUpId} already rejected; ignoring duplicate failure callback.", topUp.Id);
                return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.Success);
            }

            topUp.Wallet = await _context.Wallets.FirstAsync(w => w.Id == topUp.WalletId, cancellationToken);
            topUp.RejectViaGateway($"Giao dịch VNPay thất bại. Mã GD: {transactionNo}", now);

            await _auditLogService.LogAsync(
                action: "VNPayFailed",
                entityName: "TopUpRequest",
                entityId: topUp.Id.ToString(),
                userId: topUp.Wallet.UserId,
                oldValues: null,
                newValues: new { Amount = topUp.Amount, GatewayRef = txnRef, TransactionNo = transactionNo },
                cancellationToken: cancellationToken);

            await _context.SaveChangesAsync(cancellationToken);
            await dbTx.CommitAsync(cancellationToken);

            _logger.LogWarning("Top-up {Outcome} | TopUpId={TopUpId} gateway rejection", "Failed", topUp.Id);
            return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.Success);
        }

        // Admin manually rejected this top-up: do NOT auto-credit on a late gateway success.
        // Record an audit entry for manual reconciliation and acknowledge cleanly.
        if (topUp.Status == TopUpRequestStatus.Rejected && topUp.ProcessedByAdminId.HasValue)
        {
            var walletUserId = await _context.Wallets.AsNoTracking()
                .Where(w => w.Id == topUp.WalletId)
                .Select(w => (Guid?)w.UserId)
                .FirstOrDefaultAsync(cancellationToken);

            await _auditLogService.LogAsync(
                action: "TopUpGatewaySuccessAfterAdminReject",
                entityName: "TopUpRequest",
                entityId: topUp.Id.ToString(),
                userId: walletUserId,
                oldValues: new { Status = topUp.Status.ToString(), topUp.ProcessedByAdminId, topUp.RejectionReason },
                newValues: new { Amount = topUp.Amount, GatewayRef = txnRef, TransactionNo = transactionNo, ManualReconciliationRequired = true },
                cancellationToken: cancellationToken);

            await _context.SaveChangesAsync(cancellationToken);
            await dbTx.CommitAsync(cancellationToken);

            _logger.LogWarning(
                "Top-up {Outcome} | TopUpId={TopUpId} gateway success after admin rejection",
                "ManualReviewRequired", topUp.Id);
            return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.Success);
        }

        // Lock wallet row (Pending top-up, or gateway-rejected top-up recovering via late verified success)
        var wallet = await _context.Wallets
            .FromSqlInterpolated($"SELECT * FROM \"Wallets\" WHERE \"Id\" = {topUp.WalletId} FOR UPDATE")
            .FirstOrDefaultAsync(cancellationToken);

        if (wallet == null)
        {
            _logger.LogError("Payment webhook: StudentWallet {WalletId} not found for TopUp {TopUpId}", topUp.StudentWalletId, topUp.Id);
            return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.NotFound);
        }

        topUp.Wallet = wallet;

        var ledgerEntry = wallet.CreditAvailable(
            topUp.Amount,
            now,
            new WalletLedgerEntry(
                WalletTransactionType.TopUpCredit,
                ReferenceType: "TopUpRequest",
                ReferenceId: topUp.Id,
                Description: $"Nạp tiền trực tuyến VNPay: {txnRef}",
                Reason: $"VNPay TransactionNo: {transactionNo}"));

        _context.WalletTransactions.Add(ledgerEntry);
        topUp.ConfirmViaGateway(transactionNo, now);

        var messages = await _notifications.CreateAsync(new StudentTopUpConfirmedNotice(
            topUp.Id,
            topUp.Wallet.StudentProfileId ?? Guid.Empty,
            topUp.Wallet.UserId,
            new MoneyDto(topUp.Amount, "VND"),
            Guid.Empty) { OccurredAt = now }, cancellationToken);

        await _auditLogService.LogAsync(
            action: "VNPayConfirmed",
            entityName: "TopUpRequest",
            entityId: topUp.Id.ToString(),
            userId: topUp.Wallet.UserId,
            oldValues: null,
            newValues: new { Amount = topUp.Amount, GatewayRef = txnRef, TransactionNo = transactionNo },
            cancellationToken: cancellationToken);

        await _context.SaveChangesAsync(cancellationToken);
        await dbTx.CommitAsync(cancellationToken);
        await _notifications.SendAsync(messages, cancellationToken);

        _logger.LogInformation("Top-up {Outcome} | TopUpId={TopUpId}", "Succeeded", topUp.Id);
        return _paymentGateway.BuildAcknowledgement(PaymentWebhookOutcome.Success);
    }
}
