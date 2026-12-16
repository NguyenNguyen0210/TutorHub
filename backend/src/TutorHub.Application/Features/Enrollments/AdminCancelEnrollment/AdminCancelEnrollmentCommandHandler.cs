using MediatR;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Common.Exceptions;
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
                Reason: request.Reason,
                EnforceMinimumNotice: false,
                IgnoreQueryFilters: true,
                ReferenceType: "AdminEnrollmentCancellation",
                AuditAction: "ENROLLMENT_ADMIN_CANCELLED",
                EscrowDebitDescription: "Admin hoàn học phí tạm giữ khi hủy khóa học",
                StudentRefundDescription: "Admin hủy khóa học — hoàn học phí",
                TransactionDescription: "Admin-cancelled enrollment refund",
                ActiveDisputeConflictMessage: "Cannot cancel enrollment while sessions have active disputes. Please resolve all disputes first.",
                ValidateAuthorizationAndStatus: enrollment =>
                {
                    if (enrollment.Status == EnrollmentStatus.Completed)
                    {
                        throw new ConflictException("Cannot cancel an enrollment that is already completed.");
                    }

                    if (enrollment.Status == EnrollmentStatus.Cancelled)
                    {
                        throw new ConflictException("Enrollment is already cancelled.");
                    }
                }),
            cancellationToken);
    }
}
