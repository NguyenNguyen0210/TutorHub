namespace TutorHub.Application.Features.Administration.Dashboard.DTOs;

public record RevenueChartDto(
    int Months,
    string FromMonth,
    string ToMonth,
    IReadOnlyList<RevenueChartDataPointDto> Data
);
