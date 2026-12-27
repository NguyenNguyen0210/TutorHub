namespace TutorHub.Application.Features.Administration.Dashboard.DTOs;

public record FinancialStatsDto(
    decimal TotalGmv,
    decimal NetGmv,
    decimal TotalPlatformRevenue,
    decimal TotalTutorPayouts,
    decimal TotalRefundedAmount,
    decimal PendingRefundAmount = 0
);
