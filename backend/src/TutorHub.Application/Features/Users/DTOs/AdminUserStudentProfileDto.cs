using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Users.DTOs;

public record AdminUserStudentProfileDto(
    int TotalBookingsAsStudent,
    decimal TotalSpent
);
