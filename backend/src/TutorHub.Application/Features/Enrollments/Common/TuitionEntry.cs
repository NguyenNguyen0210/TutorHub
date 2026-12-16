using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Enrollments.Common;

internal sealed class TuitionEntry
{
    public Guid BookingId { get; init; }
    public decimal Released { get; init; }
    public decimal Refunded { get; init; }

    public static IQueryable<TuitionEntry> From(IAppDbContext db) =>
        db.Transactions.Where(t =>
            (t.Type == TransactionType.SessionPayoutCredit && t.Status == TransactionStatus.Released) ||
            (t.Type == TransactionType.StudentRefund &&
             (t.Status == TransactionStatus.Succeeded || t.Status == TransactionStatus.Refunded) &&
             // Older settlements replaced the gateway reference, but logged the excess refund by ID.
             (t.PaymentGatewayRef == null || !t.PaymentGatewayRef.StartsWith("LateIpnRefund-")) &&
             !db.AuditLogs.Any(a => a.EntityName == "Transaction" && a.EntityId == t.Id.ToString()
                 && a.Action == "LateIpnRefundRequired")))
        .Select(t => new TuitionEntry
        {
            BookingId = t.BookingId,
            // Amount is tutor gross, including the platform fee, even for a split session.
            Released = t.Type == TransactionType.SessionPayoutCredit ? t.Amount : 0m,
            Refunded = t.Type == TransactionType.StudentRefund ? t.Amount : 0m
        });
}
