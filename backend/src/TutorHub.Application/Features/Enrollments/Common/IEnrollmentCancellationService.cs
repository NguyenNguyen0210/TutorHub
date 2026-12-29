using TutorHub.Application.Features.Bookings.DTOs;

namespace TutorHub.Application.Features.Enrollments.Common;

public interface IEnrollmentCancellationService
{
    Task<EnrollmentDto> CancelAsync(EnrollmentCancellationRequest request, CancellationToken cancellationToken);
}
