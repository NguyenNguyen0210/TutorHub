namespace TutorHub.Api.Contracts.Auth;

public record VerifyResetOtpRequest(
    string Email,
    string Otp
);
