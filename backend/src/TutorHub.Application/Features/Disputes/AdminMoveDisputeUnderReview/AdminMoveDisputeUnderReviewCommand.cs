using MediatR;
using TutorHub.Application.Features.Disputes.DTOs;

namespace TutorHub.Application.Features.Disputes.AdminMoveDisputeUnderReview;

public record AdminMoveDisputeUnderReviewCommand(
    Guid DisputeId
) : IRequest<DisputeDto>;
