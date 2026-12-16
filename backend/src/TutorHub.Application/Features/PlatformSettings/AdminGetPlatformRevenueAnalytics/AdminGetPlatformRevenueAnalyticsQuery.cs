using MediatR;
using TutorHub.Application.Features.PlatformSettings.DTOs;

namespace TutorHub.Application.Features.PlatformSettings.AdminGetPlatformRevenueAnalytics;

public record AdminGetPlatformRevenueAnalyticsQuery : IRequest<PlatformRevenueAnalyticsDto>;
