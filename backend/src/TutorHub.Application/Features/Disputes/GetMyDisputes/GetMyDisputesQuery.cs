using MediatR;
using TutorHub.Application.Features.Disputes.DTOs;

namespace TutorHub.Application.Features.Disputes.GetMyDisputes;

public record GetMyDisputesQuery : IRequest<IReadOnlyList<DisputeDto>>;
