using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Users.DTOs;

public record AdminUserSubjectDto(
    Guid Id,
    string Name
);
