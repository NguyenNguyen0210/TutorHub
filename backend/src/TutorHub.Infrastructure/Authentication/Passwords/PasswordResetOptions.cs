using System.ComponentModel.DataAnnotations;

namespace TutorHub.Infrastructure.Authentication.Passwords;

/// <summary>
/// Dedicated server-side secret used to HMAC-SHA256 hash password-reset OTPs and
/// reset tokens before storing them in Redis, keeping raw credentials out of Redis.
/// </summary>
public sealed class PasswordResetOptions
{
    public const string SectionName = "PasswordReset";

    [Required(ErrorMessage = "Password reset HMAC secret is required.")]
    [MinLength(32, ErrorMessage = "Password reset HMAC secret must be at least 32 characters long.")]
    public string HmacSecret { get; set; } = default!;
}
