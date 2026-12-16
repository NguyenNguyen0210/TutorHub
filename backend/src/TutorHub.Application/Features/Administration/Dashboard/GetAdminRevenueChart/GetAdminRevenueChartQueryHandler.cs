using MediatR;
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
using TutorHub.Application.Features.Administration.Dashboard.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Administration.Dashboard.GetAdminRevenueChart;

public class GetAdminRevenueChartQueryHandler : IRequestHandler<GetAdminRevenueChartQuery, RevenueChartDto>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;

    public GetAdminRevenueChartQueryHandler(IAppDbContext context, IClock clock)
    {
        _context = context;
        _clock = clock;
    }

    public async Task<RevenueChartDto> Handle(GetAdminRevenueChartQuery request, CancellationToken cancellationToken)
    {
        // 1. Calculate Vietnam Timezone Reporting Boundary (UTC+7)
        var nowUtc = _clock.UtcNow;
        var nowVn = nowUtc.AddHours(7);
        var currentMonthStartVn = new DateTime(nowVn.Year, nowVn.Month, 1, 0, 0, 0, DateTimeKind.Unspecified);

        // Start from (Months - 1) months prior up to the current month inclusive
        var startMonthVn = currentMonthStartVn.AddMonths(-(request.Months - 1));
        var nextMonthStartVn = currentMonthStartVn.AddMonths(1);

        // Convert VN boundaries to UTC for querying PostgreSQL
        var startUtc = DateTime.SpecifyKind(startMonthVn.AddHours(-7), DateTimeKind.Utc);
        var endUtc = DateTime.SpecifyKind(nextMonthStartVn.AddHours(-7), DateTimeKind.Utc);

        // Generate full ordered sequence of months (ISO YYYY-MM)
        var monthsList = new List<string>();
        for (var m = startMonthVn; m < nextMonthStartVn; m = m.AddMonths(1))
        {
            monthsList.Add(m.ToString("yyyy-MM"));
        }

        // 2. Query Financial Transactions in range (Held, Released, Refunded)
        var rawTransactions = await _context.Transactions
            .AsNoTracking()
            .Where(t => t.CreatedAt >= startUtc && t.CreatedAt < endUtc)
            .Select(t => new
            {
                t.CreatedAt,
                t.ReleasedAt,
                t.Status,
                t.Type,
                t.Amount,
                t.PlatformFeeAmount,
                t.PayoutAmount
            })
            .ToListAsync(cancellationToken);

        // 3. Query Bookings in range
        var rawBookings = await _context.Bookings
            .AsNoTracking()
            .Where(b => b.CreatedAt >= startUtc && b.CreatedAt < endUtc)
            .Select(b => new
            {
                b.CreatedAt,
                b.Status
            })
            .ToListAsync(cancellationToken);

        // 4. Map and aggregate with Zero-Fill guarantee
        var chartData = monthsList.Select(month =>
        {
            // Filter records belonging to this month in Vietnam Time (+7 hours)
            var monthTx = rawTransactions.Where(t => t.CreatedAt.AddHours(7).ToString("yyyy-MM") == month).ToList();
            var monthBk = rawBookings.Where(b => b.CreatedAt.AddHours(7).ToString("yyyy-MM") == month).ToList();

            var releasedTx = monthTx.Where(t => t.Type == TransactionType.SessionPayoutCredit
                && (t.Status == TransactionStatus.Released || (t.Status == TransactionStatus.Succeeded && t.ReleasedAt != null))).ToList();
            var refundedTx = monthTx.Where(t => t.Type == TransactionType.StudentRefund && (t.Status == TransactionStatus.Succeeded || t.Status == TransactionStatus.Refunded)).ToList();
            var bookingPayments = monthTx.Where(t => t.Type == TransactionType.BookingPayment
                && (t.Status == TransactionStatus.Held || t.Status == TransactionStatus.Succeeded || t.Status == TransactionStatus.Released)).ToList();

            decimal bookingGmv = bookingPayments.Sum(t => t.Amount);
            decimal refundedAmount = refundedTx.Sum(t => t.Amount);
            decimal feeReversals = monthTx.Where(t => t.Type == TransactionType.PlatformFeeReversal && t.Status == TransactionStatus.Succeeded).Sum(t => t.PlatformFeeAmount);

            decimal totalGmv = bookingGmv;
            decimal netGmv = Math.Max(0m, bookingGmv - refundedAmount);
            decimal platformRevenue = releasedTx.Sum(t => t.PlatformFeeAmount) - feeReversals;
            decimal tutorPayouts = releasedTx.Sum(t => t.PayoutAmount);

            int totalBookings = monthBk.Count;
            // Wave 3: learning progress lives on Enrollment/Session; chart counts paid bookings.
            int paidBookings = monthBk.Count(b => b.Status == BookingStatus.Paid);

            return new RevenueChartDataPointDto(
                Month: month,
                TotalBookings: totalBookings,
                PaidBookings: paidBookings,
                TotalGmv: totalGmv,
                NetGmv: netGmv,
                PlatformRevenue: platformRevenue,
                TutorPayouts: tutorPayouts
            );
        }).ToList();

        return new RevenueChartDto(
            Months: request.Months,
            FromMonth: monthsList.First(),
            ToMonth: monthsList.Last(),
            Data: chartData
        );
    }
}
