using Microsoft.EntityFrameworkCore;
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
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Bookings;

/// <summary>
/// a booking owns many transactions (payment + payouts +
/// refunds), so the single "payment transaction" is resolved explicitly by
/// (BookingId, BookingPayment) instead of a 1:1 navigation.
/// </summary>
public static class BookingPaymentTransactionExtensions
{
    public static Task<Transaction?> GetPaymentTransactionAsync(
        this IAppDbContext context,
        Guid bookingId,
        CancellationToken cancellationToken)
    {
        return context.Transactions
            .Where(t => t.BookingId == bookingId && t.Type == TransactionType.BookingPayment)
            .OrderByDescending(t => t.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
