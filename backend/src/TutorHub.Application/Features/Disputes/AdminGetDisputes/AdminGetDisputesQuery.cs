using MediatR;
using TutorHub.Application.Features.Disputes.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Disputes.AdminGetDisputes;

public record AdminGetDisputesQuery(
    DisputeStatus? Status = null,
    int PageNumber = 1,
    int PageSize = 20,
    string? Search = null
) : IRequest<AdminDisputeListResponseDto>;
