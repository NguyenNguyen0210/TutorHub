using TutorHub.Application.Features.Disputes.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Disputes.AdminGetDisputeInvestigation;

public class SessionInvestigationDto
{
    public Guid Id { get; set; }
    public int SessionNumber { get; set; }
    public SessionStatus Status { get; set; }
    public DateTime? StartAt { get; set; }
    public DateTime? EndAt { get; set; }
    public decimal SessionPrice { get; set; }
    public decimal EarningAmount { get => SessionPrice; set => SessionPrice = value; }
    public bool IsPayoutReleased { get; set; }
    public DateTime? GracePeriodStartedAt { get; set; }
    public DateTime? GracePeriodEndsAt { get; set; }
    public bool HasIssueReport { get; set; }
    public string? IssueReportReason { get; set; }
    public string? IssueReportDescription { get; set; }
    public DateTime? IssueReportedAt { get; set; }
    public Guid? IssueReportedByUserId { get; set; }
}
