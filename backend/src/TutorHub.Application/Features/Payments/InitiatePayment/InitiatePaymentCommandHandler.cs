using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Features.Payments.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Payments.InitiatePayment;

public class InitiatePaymentCommandHandler : IRequestHandler<InitiatePaymentCommand, PaymentRedirectDto>
{
    private readonly IAppDbContext _context;
    private readonly IPaymentGateway _paymentGateway;
    private readonly IClock _clock;
    private readonly ICurrentUserService _currentUserService;
    private readonly ITransactionLock _transactionLock;

    public InitiatePaymentCommandHandler(
        IAppDbContext context,
        IPaymentGateway paymentGateway,
        IClock clock,
        ICurrentUserService currentUserService,
        ITransactionLock transactionLock)
    {
        _context = context;
        _paymentGateway = paymentGateway;
        _clock = clock;
        _currentUserService = currentUserService;
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
    }

    public async Task<PaymentRedirectDto> Handle(InitiatePaymentCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        string merchantRef;
        decimal totalPrice;
        Guid bookingId;
        DateTime createdAt;
        DateTime expireAt;

        await using (var transaction = await _transactionLock.BeginTransactionAsync(_context, cancellationToken))
        {
            // Lock the booking row before deciding whether a new payment attempt may be issued
            // so concurrent wallet payment, cancellation, webhook settlement, or expiry serialize cleanly.
            await _transactionLock.LockRowAsync(
                _context,
                $"SELECT 1 FROM \"Bookings\" WHERE \"Id\" = {request.BookingId} FOR UPDATE",
                cancellationToken);

            var booking = await _context.Bookings
                .AsNoTracking()
                .Where(b => b.Id == request.BookingId)
                .Select(b => new
                {
                    b.Id,
                    b.Status,
                    b.HoldingExpiresAt,
                    b.TotalPrice,
                    StudentUserId = b.StudentProfile.UserId
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (booking == null)
            {
                throw new NotFoundException("Booking", request.BookingId);
            }

            // 1. Ownership validation
            if (booking.StudentUserId != userId)
            {
                throw new ForbiddenException("You do not have permission to pay for this booking.");
            }

            // 2. Status validation on fresh post-lock state
            if (booking.Status != BookingStatus.Holding)
            {
                throw new ConflictException($"Booking cannot be paid in '{booking.Status}' status. Booking must be Holding.");
            }

            // 3. Expiration validation using clock read AFTER acquiring the booking lock
            createdAt = _clock.UtcNow;
            if (!booking.HoldingExpiresAt.HasValue || booking.HoldingExpiresAt.Value <= createdAt)
            {
                throw new BadRequestException("Booking holding time has expired. Please create a new booking.");
            }

            // 4. Generate unique Merchant Reference and persist Pending attempt in the same transaction
            merchantRef = $"THB{createdAt:yyMMddHHmmss}{Guid.NewGuid().ToString("N")[..6].ToUpper()}";
            totalPrice = booking.TotalPrice;
            bookingId = booking.Id;
            expireAt = booking.HoldingExpiresAt.Value;

            // Keep every gateway attempt so a delayed callback can always be found.
            var attempt = new Transaction
            {
                Id = Guid.NewGuid(),
                BookingId = bookingId,
                Amount = totalPrice,
                Status = TransactionStatus.Pending,
                PlatformFeeRate = 0,
                PlatformFeeAmount = 0,
                PayoutAmount = totalPrice,
                PaymentGatewayRef = merchantRef,
                CreatedAt = createdAt
            };
            _context.Transactions.Add(attempt);

            if (_context.CurrentRequest is { } intent) intent.ResultId = attempt.Id;
            await _context.SaveChangesAsync(cancellationToken);

            if (transaction != null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }

        // 5. Build hosted payment redirect AFTER commit so no DB row lock is held during external/URL work.
        // Keep vnp_OrderInfo plain ASCII without diacritics or special characters per VNPay 2.1.0 guidelines.
        var paymentReq = new PaymentRedirectRequest(
            MerchantReference: merchantRef,
            Amount: totalPrice,
            OrderInfo: $"Thanh toan khoa hoc TutorHub {merchantRef}",
            IpAddress: request.IpAddress,
            CreatedAt: createdAt,
            ExpireAt: expireAt
        );

        var paymentUrl = _paymentGateway.CreateRedirect(paymentReq);

        return new PaymentRedirectDto(
            PaymentUrl: paymentUrl,
            MerchantReference: merchantRef,
            BookingId: bookingId,
            ExpireAt: expireAt
        );
    }
}
