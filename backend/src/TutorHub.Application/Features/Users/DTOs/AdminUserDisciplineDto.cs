using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Users.DTOs;

public record AdminUserDisciplineDto(string Action, string? Reason, string? AdminName, DateTime CreatedAt);
