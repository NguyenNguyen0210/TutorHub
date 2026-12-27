using TutorHub.Application.Features.Disputes.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Disputes.AdminGetDisputeInvestigation;

public class DisputeInvestigationDto
{
    public DisputeDto Dispute { get; set; } = default!;

    public SessionInvestigationDto Session { get; set; } = default!;

    public EnrollmentInvestigationDto Enrollment { get; set; } = default!;

    public List<InvestigationMessageDto> ConversationSnippet { get; set; } = new();

    public FinancialInvestigationDto FinancialSummary { get; set; } = default!;
}
