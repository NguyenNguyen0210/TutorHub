namespace TutorHub.Application.Features.Services.DTOs;

public record ServiceMetricsDto(
    int EnrolledCount,
    int CompletedCount,
    double SatisfactionRate
);
