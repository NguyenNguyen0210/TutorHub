using MediatR;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Common.Exceptions;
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
                Reason: request.Reason,
                EnforceMinimumNotice: false,
                IgnoreQueryFilters: false,
                ReferenceType: "TutorCannotContinueCancellation",
                AuditAction: "ENROLLMENT_TUTOR_CANNOT_CONTINUE",
                EscrowDebitDescription: "Hoàn học phí tạm giữ do gia sư ngừng giảng dạy",
                StudentRefundDescription: "Hoàn tiền do gia sư không thể tiếp tục",
                TransactionDescription: "Tutor-cannot-continue enrollment refund",
                ActiveDisputeConflictMessage: "Cannot discontinue an enrollment with active disputes. Resolve the disputes first.",
                ValidateAuthorizationAndStatus: enrollment =>
                {
                    if (enrollment.TutorProfile.UserId != userId)
                    {
                        throw new ForbiddenException("Only the assigned tutor can report inability to continue.");
                    }

                    if (enrollment.Status != EnrollmentStatus.Active)
                    {
                        throw new ConflictException($"Cannot discontinue an enrollment in '{enrollment.Status}' status. Only Active enrollments can be discontinued.");
                    }
                }),
            cancellationToken);
    }
}
