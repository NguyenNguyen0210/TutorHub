namespace TutorHub.Application.Features.Administration.Dashboard.DTOs;

public record RevenueChartDataPointDto(
    string Month,
    int TotalBookings,
    int PaidBookings,
    decimal TotalGmv,
    decimal NetGmv,
    decimal PlatformRevenue,
    decimal TutorPayouts
);
