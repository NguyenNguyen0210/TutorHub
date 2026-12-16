namespace TutorHub.Application.Abstractions.Authentication;

public enum OtpVerificationStatus
{
    Success,
    InvalidOtp,
    ExpiredOrNotFound,
    MaxAttemptsExceeded
}

public interface IPasswordResetOtpStore
{
    Task<bool> TryAcquireOtpCooldownAsync(
        string email,
        TimeSpan cooldown,
        int maxRequestsPerHour,
        CancellationToken cancellationToken = default);

    Task SetOtpAsync(string email, string otp, TimeSpan expiry, CancellationToken cancellationToken = default);

    Task<OtpVerificationStatus> VerifyAndConsumeOtpAsync(string email, string otp, CancellationToken cancellationToken = default);

    Task SetResetTokenAsync(string email, string resetToken, TimeSpan expiry, CancellationToken cancellationToken = default);

    Task<bool> ValidateAndConsumeResetTokenAsync(string email, string resetToken, CancellationToken cancellationToken = default);
}
