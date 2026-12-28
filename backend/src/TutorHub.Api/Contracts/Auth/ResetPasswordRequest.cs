namespace TutorHub.Api.Contracts.Auth;

public record ResetPasswordRequest(
    string Email,
    string ResetToken,
    string NewPassword
);
