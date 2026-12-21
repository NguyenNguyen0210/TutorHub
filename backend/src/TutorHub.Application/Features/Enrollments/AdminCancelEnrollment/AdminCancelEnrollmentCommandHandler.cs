using MediatR;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Enrollments.AdminCancelEnrollment;

public class AdminCancelEnrollmentCommandHandler : IRequestHandler<AdminCancelEnrollmentCommand, EnrollmentDto>
{
    private readonly ICurrentUserService _currentUserService;
    private readonly IEnrollmentCancellationService _cancellationService;

    public AdminCancelEnrollmentCommandHandler(
        ICurrentUserService currentUserService,
        IEnrollmentCancellationService cancellationService)
    {
        _currentUserService = currentUserService;
        _cancellationService = cancellationService;
    }

    public Task<EnrollmentDto> Handle(AdminCancelEnrollmentCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();
        if (_currentUserService.Role != UserRole.Admin)
        {
            throw new ForbiddenException("Only administrators have permission to perform administrative enrollment cancellation.");
        }

        return _cancellationService.CancelAsync(
            new EnrollmentCancellationRequest(
                EnrollmentId: request.EnrollmentId,
                ActorUserId: userId,
                CancelledBy: CancelledBy.Admin,
                Reason: request.Reason),
            cancellationToken);
    }
}
