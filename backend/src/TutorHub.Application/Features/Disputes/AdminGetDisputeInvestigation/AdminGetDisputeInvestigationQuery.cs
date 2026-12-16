using MediatR;

namespace TutorHub.Application.Features.Disputes.AdminGetDisputeInvestigation;

public record AdminGetDisputeInvestigationQuery(Guid DisputeId) : IRequest<DisputeInvestigationDto>;
