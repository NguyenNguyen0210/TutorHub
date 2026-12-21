using MediatR;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Enrollments.TutorCannotContinue;

public class TutorCannotContinueCommandHandler : IRequestHandler<TutorCannotContinueCommand, EnrollmentDto>
{
    private readonly ICurrentUserService _currentUserService;
    private readonly IEnrollmentCancellationService _cancellationService;

    public TutorCannotContinueCommandHandler(
        ICurrentUserService currentUserService,
        IEnrollmentCancellationService cancellationService)
    {
        _currentUserService = currentUserService;
        _cancellationService = cancellationService;
    }

    public Task<EnrollmentDto> Handle(TutorCannotContinueCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        return _cancellationService.CancelAsync(
            new EnrollmentCancellationRequest(
                EnrollmentId: request.EnrollmentId,
                ActorUserId: userId,
                CancelledBy: CancelledBy.Tutor,
                Reason: request.Reason),
            cancellationToken);
    }
}
