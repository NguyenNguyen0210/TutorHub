using TutorHub.Application.Features.Bookings.DTOs;

namespace TutorHub.Application.Features.Enrollments.DTOs;

public sealed record EnrollmentDetailDto : EnrollmentDto
{
    public EnrollmentDetailDto(EnrollmentDto source) : base(source) { }

    public required string StudentName { get; init; }
    public required string TutorName { get; init; }
    public string? StudentAvatarUrl { get; init; }
    public string? TutorAvatarUrl { get; init; }
    public required decimal ReleasedAmount { get; init; }
    public required decimal RefundedAmount { get; init; }
}
