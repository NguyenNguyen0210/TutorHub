namespace TutorHub.Application.Features.PlatformSettings.DTOs;

public class PlatformDisputeMetricsDto
{
    public int TotalDisputes { get; set; }
    public int OpenDisputes { get; set; }
    public int UnderReviewDisputes { get; set; }
    public int ResolvedDisputes { get; set; }
    public int DismissedDisputes { get; set; }
    public decimal TotalRefundedToStudents { get; set; }
    public decimal TotalFeeReversed { get; set; }
}
