namespace TutorHub.Application.Features.PlatformSettings.DTOs;

public class PlatformRevenueAnalyticsDto
{
    public decimal GrossBookingVolume { get; set; }
    public decimal GrossReleasedEarnings { get; set; }
    public decimal RecognizedPlatformFee { get; set; }
    public decimal PlatformFeeReversals { get; set; }
    public decimal NetRecognizedPlatformRevenue { get; set; }
    public decimal UnrecognizedPendingPlatformFee { get; set; }

    public PlatformDisputeMetricsDto DisputeMetrics { get; set; } = new();
}
