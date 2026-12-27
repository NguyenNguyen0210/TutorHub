using TutorHub.Application.Features.Disputes.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Disputes.AdminGetDisputeInvestigation;

public class EnrollmentInvestigationDto
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public EnrollmentStatus Status { get; set; }
    public decimal TotalAmount { get; set; }
    public int TotalSessions { get; set; }
    public int CompletedSessions { get; set; }
    public decimal PlatformFeeRate { get; set; }
}
