using FluentValidation;
using MediatR;
using TutorHub.Application.Features.Disputes.DTOs;

namespace TutorHub.Application.Features.Disputes.SubmitDisputeResponse;

public record SubmitDisputeResponseCommand(Guid DisputeId, Guid SubmissionId, string Content) : IRequest<DisputeResponseDto>;
