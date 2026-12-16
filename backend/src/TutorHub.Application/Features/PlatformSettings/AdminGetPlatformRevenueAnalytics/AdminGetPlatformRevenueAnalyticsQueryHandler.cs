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
using TutorHub.Application.Features.PlatformSettings.DTOs;
using TutorHub.Domain.Enums;
using TutorHub.Domain.Services;

namespace TutorHub.Application.Features.PlatformSettings.AdminGetPlatformRevenueAnalytics;

public class AdminGetPlatformRevenueAnalyticsQueryHandler : IRequestHandler<AdminGetPlatformRevenueAnalyticsQuery, PlatformRevenueAnalyticsDto>
{
    private readonly IAppDbContext _context;

    public AdminGetPlatformRevenueAnalyticsQueryHandler(IAppDbContext context)
    {
        _context = context;
    }

    public async Task<PlatformRevenueAnalyticsDto> Handle(AdminGetPlatformRevenueAnalyticsQuery request, CancellationToken cancellationToken)
    {
        // 1. Gross booking volume (all completed / succeeded booking payments)
        var grossBookingVolume = await _context.Transactions
            .AsNoTracking()
            .Where(t => t.Type == TransactionType.BookingPayment &&
                        (t.Status == TransactionStatus.Held || t.Status == TransactionStatus.Succeeded || t.Status == TransactionStatus.Released))
            .SumAsync(t => t.Amount, cancellationToken);

        // 2. Gross released earnings
        var grossReleasedEarnings = await _context.Transactions
            .AsNoTracking()
            .Where(t => t.Type == TransactionType.SessionPayoutCredit
                && (t.Status == TransactionStatus.Released || (t.Status == TransactionStatus.Succeeded && t.ReleasedAt != null)))
            .SumAsync(t => t.Amount, cancellationToken);

        // 3. Recognized platform fee
        var recognizedFee = await _context.Transactions
            .AsNoTracking()
            .Where(t => t.Type == TransactionType.SessionPayoutCredit
                && (t.Status == TransactionStatus.Released || (t.Status == TransactionStatus.Succeeded && t.ReleasedAt != null)))
            .SumAsync(t => t.PlatformFeeAmount, cancellationToken);

        // 4. Platform fee reversals (from dispute adjustments)
        var feeReversals = await _context.Transactions
            .AsNoTracking()
            .Where(t => t.Type == TransactionType.PlatformFeeReversal && t.Status == TransactionStatus.Succeeded)
            .SumAsync(t => t.PlatformFeeAmount, cancellationToken);

        // 5. Net recognized platform revenue
        var netRevenue = recognizedFee - feeReversals;

        // 6. Unrecognized pending platform fee (pending escrow sessions, excluding full-refund Completed sessions)
        var pendingSessions = await _context.Sessions
            .AsNoTracking()
            .Where(s => !s.IsPayoutReleased
                && s.Status != SessionStatus.Cancelled
                && s.Status != SessionStatus.Completed)
            .Select(s => new { s.SessionPrice, s.Enrollment.PlatformFeeRate })
            .ToListAsync(cancellationToken);

        var unrecognizedPendingFee = pendingSessions.Sum(s =>
            PlatformFeeCalculator.SplitGross(s.SessionPrice, s.PlatformFeeRate).Fee);

        // 7. Dispute Metrics
        var disputeCounts = await _context.Disputes
            .AsNoTracking()
            .GroupBy(d => d.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var totalDisputes = disputeCounts.Sum(d => d.Count);
        var openDisputes = disputeCounts
            .Where(d => d.Status == DisputeStatus.Open
                || d.Status == DisputeStatus.RequiresAdminFinancialIntervention
                || d.Status == DisputeStatus.RequiresAdminRefundSettlement)
            .Sum(d => d.Count);
        var underReviewDisputes = disputeCounts
            .Where(d => d.Status == DisputeStatus.UnderReview)
            .Sum(d => d.Count);
        var resolvedDisputes = disputeCounts
            .Where(d => d.Status == DisputeStatus.Resolved)
            .Sum(d => d.Count);
        var dismissedDisputes = disputeCounts
            .Where(d => d.Status == DisputeStatus.Dismissed)
            .Sum(d => d.Count);

        var totalRefunded = await _context.Transactions
            .AsNoTracking()
            .Where(t => t.Type == TransactionType.StudentRefund
                && t.Status == TransactionStatus.Succeeded
                && t.DisputeId != null)
            .SumAsync(t => t.Amount, cancellationToken);

        return new PlatformRevenueAnalyticsDto
        {
            GrossBookingVolume = grossBookingVolume,
            GrossReleasedEarnings = grossReleasedEarnings,
            RecognizedPlatformFee = recognizedFee,
            PlatformFeeReversals = feeReversals,
            NetRecognizedPlatformRevenue = netRevenue,
            UnrecognizedPendingPlatformFee = unrecognizedPendingFee,
            DisputeMetrics = new PlatformDisputeMetricsDto
            {
                TotalDisputes = totalDisputes,
                OpenDisputes = openDisputes,
                UnderReviewDisputes = underReviewDisputes,
                ResolvedDisputes = resolvedDisputes,
                DismissedDisputes = dismissedDisputes,
                TotalRefundedToStudents = totalRefunded,
                TotalFeeReversed = feeReversals
            }
        };
    }
}
