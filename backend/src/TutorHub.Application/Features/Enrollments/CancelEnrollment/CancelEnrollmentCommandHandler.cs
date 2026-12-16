using MediatR;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Enrollments.CancelEnrollment;

public class CancelEnrollmentCommandHandler : IRequestHandler<CancelEnrollmentCommand, EnrollmentDto>
{
    private readonly ICurrentUserService _currentUserService;
    private readonly IEnrollmentCancellationService _cancellationService;

    public CancelEnrollmentCommandHandler(
        ICurrentUserService currentUserService,
        IEnrollmentCancellationService cancellationService)
    {
        _currentUserService = currentUserService;
        _cancellationService = cancellationService;
    }

    public Task<EnrollmentDto> Handle(CancelEnrollmentCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        return _cancellationService.CancelAsync(
            new EnrollmentCancellationRequest(
                EnrollmentId: request.EnrollmentId,
                ActorUserId: userId,
                CancelledBy: CancelledBy.Student,
                Reason: request.Reason,
                EnforceMinimumNotice: true,
                IgnoreQueryFilters: false,
                ReferenceType: "EnrollmentCancellation",
                AuditAction: "ENROLLMENT_CANCELLED",
                EscrowDebitDescription: "Hoàn học phí tạm giữ khi học viên hủy khóa học",
                StudentRefundDescription: "Hoàn tiền hủy khóa học",
                TransactionDescription: "Student-cancelled enrollment refund",
                ActiveDisputeConflictMessage: "Cannot cancel enrollment while sessions have active disputes. Please resolve all disputes first.",
                ValidateAuthorizationAndStatus: enrollment =>
                {
                    if (enrollment.StudentProfile.UserId != userId)
                    {
                        throw new ForbiddenException("You are not authorized to cancel this enrollment.");
                    }

                    if (enrollment.Status != EnrollmentStatus.Active)
                    {
                        throw new ConflictException($"Cannot cancel an enrollment in '{enrollment.Status}' status. Only Active enrollments can be cancelled.");
                    }
                }),
            cancellationToken);
    }
}
