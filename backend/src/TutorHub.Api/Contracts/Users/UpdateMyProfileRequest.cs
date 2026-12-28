namespace TutorHub.Api.Contracts.Users;

public record UpdateMyProfileRequest(
    string FullName,
    string? Phone = null,
    string? AvatarUrl = null
);
