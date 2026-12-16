using System.Data;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Features.Bookings;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Wallets.Common;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Payments.PayBookingFromWallet;

public class PayBookingFromWalletCommandHandler : IRequestHandler<PayBookingFromWalletCommand, PayBookingFromWalletResultDto>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly ICurrentUserService _currentUserService;
    private readonly IEnrollmentActivationService _activationService;
    private readonly ILogger<PayBookingFromWalletCommandHandler> _logger;
    private readonly ITransactionLock _transactionLock;

    public PayBookingFromWalletCommandHandler(
        IAppDbContext context,
        IClock clock,
        ICurrentUserService currentUserService,
        IEnrollmentActivationService activationService,
        ILogger<PayBookingFromWalletCommandHandler> logger,
        ITransactionLock transactionLock)
    {
        _context = context;
        _clock = clock;
        _currentUserService = currentUserService;
        _activationService = activationService;
        _logger = logger;
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
    }

    public async Task<PayBookingFromWalletResultDto> Handle(PayBookingFromWalletCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var executionStrategy = _context.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            await using var tx = await _context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

            // Serialize every payment method for this booking before reading its status.
            var booking = await _context.Bookings
                .FromSqlInterpolated($"SELECT * FROM \"Bookings\" WHERE \"Id\" = {request.BookingId} FOR UPDATE")
                .Include(b => b.StudentProfile).ThenInclude(s => s.User)
                .Include(b => b.TutorProfile).ThenInclude(t => t.User)
                .Include(b => b.Service)
                .Include(b => b.Subject)
                .FirstOrDefaultAsync(cancellationToken);

            if (booking == null)
            {
                throw new NotFoundException("Booking", request.BookingId);
            }

            // Read clock AFTER acquiring the booking row lock so lock-wait time
            // cannot make an expired hold look still valid.
            var now = _clock.UtcNow;

            // 1. Ownership validation
            if (booking.StudentProfile.UserId != userId)
            {
                throw new ForbiddenException("You do not have permission to pay for this booking.");
            }

            // 2. Status validation
            if (booking.Status != BookingStatus.Holding)
            {
                throw new ConflictException($"Booking cannot be paid in '{booking.Status}' status. Must be Holding.");
            }

            // 3. Expiration validation
            if (!booking.HoldingExpiresAt.HasValue || booking.HoldingExpiresAt.Value <= now)
            {
                throw new BadRequestException("Booking holding time has expired. Please create a new booking.");
            }

            // 4. Lock both Student and Tutor wallets in deterministic ORDER BY Id order
            // so concurrent payment and enrollment/dispute refunds between the same pair cannot deadlock.
            var lockedWallets = await WalletLockHelper.LockByUserIdsAsync(
                _context, _transactionLock, userId, booking.TutorProfile.UserId, cancellationToken);
            var wallet = lockedWallets.FirstOrDefault(w => w.UserId == userId || w.StudentProfileId == booking.StudentProfileId)
                ?? await _context.Wallets
                    .FromSqlInterpolated($"SELECT * FROM \"Wallets\" WHERE \"StudentProfileId\" = {booking.StudentProfileId} OR \"UserId\" = {userId} FOR UPDATE")
                    .FirstOrDefaultAsync(cancellationToken);

            if (wallet == null || wallet.AvailableBalance < booking.TotalPrice)
            {
                var available = wallet?.AvailableBalance ?? 0m;
                var shortfall = booking.TotalPrice - available;
                throw new BadRequestException($"Số dư ví không đủ để thanh toán. Số dư hiện có: {available:N0} VND, Số tiền cần thanh toán: {booking.TotalPrice:N0} VND. Cần nạp thêm: {shortfall:N0} VND.");
            }

            // 5-6. Debit wallet and record immutable student ledger entry
            var studentLedger = wallet.DebitAvailable(
                booking.TotalPrice,
                now,
                new WalletLedgerEntry(
                    WalletTransactionType.CoursePaymentDebit,
                    ReferenceType: "Booking",
                    ReferenceId: booking.Id,
                    Description: $"Thanh toán khóa học #{booking.Id.ToString()[..8].ToUpper()}",
                    CreatedByUserId: userId));
            _context.WalletTransactions.Add(studentLedger);

            // A wallet payment is its own attempt; prior gateway references remain traceable.
            var paymentTx = new Transaction
            {
                Id = Guid.NewGuid(),
                BookingId = booking.Id,
                Amount = booking.TotalPrice,
                Type = TransactionType.BookingPayment,
                Status = TransactionStatus.Held,
                PaymentGatewayRef = $"STUDENT_WALLET:{booking.Id:N}",
                CreatedAt = now
            };
            _context.Transactions.Add(paymentTx);

            // 8. Update Booking Status to Paid
            booking.MarkPaid(now);

            // 9. Activate Enrollment (emits PaymentSucceededEvent for student and EnrollmentActivatedEvent for tutor)
            await _activationService.ActivateAsync(booking, now, cancellationToken);

            try
            {
                await _context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.EnrollmentsBookingIdIndex))
            {
                await tx.RollbackAsync(cancellationToken);
                _logger.LogInformation("Wallet payment: concurrent activation for Booking #{BookingId}; treated as already paid.", booking.Id);
                throw new ConflictException("This booking has already been paid and activated. No duplicate charge was applied.");
            }

            await tx.CommitAsync(cancellationToken);

            _logger.LogInformation("Student Wallet payment successful: Booking #{BookingId}, Transaction #{TxId}, Paid={Amount}, Remaining={Balance}",
                booking.Id, paymentTx.Id, booking.TotalPrice, wallet.AvailableBalance);

            return new PayBookingFromWalletResultDto
            {
                BookingId = booking.Id,
                TransactionId = paymentTx.Id,
                AmountPaid = booking.TotalPrice,
                RemainingBalance = wallet.AvailableBalance,
                PaidAt = now
            };
        });
    }
}
