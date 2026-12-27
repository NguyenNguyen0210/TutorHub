using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Users.DTOs;

public record AdminUserDetailDto(
    Guid Id,
    string Email,
    string FullName,
    string? Phone,
    string? AvatarUrl,
    UserRole Role,
    AccountStatus Status,
    DateTime CreatedAt,
    AdminUserTutorProfileDto? TutorProfile,
    AdminUserStudentProfileDto? StudentProfile,
    IReadOnlyList<AdminUserRecentBookingDto> RecentBookings
)
{
    public int AccessFailedCount { get; init; }
    public DateTime? LockoutEndAt { get; init; }
    public IReadOnlyList<AdminUserDisciplineDto> DisciplineHistory { get; init; } = Array.Empty<AdminUserDisciplineDto>();
}
