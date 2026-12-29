using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Enrollments.Common;

public sealed record EnrollmentCancellationRequest(
    Guid EnrollmentId,
    Guid ActorUserId,
    CancelledBy CancelledBy,
    string Reason);
