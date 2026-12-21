using System.Text;

namespace TutorHub.Application.Features.Auth.Common;

/// <summary>
/// Shared password rules enforced for new passwords (Register, ChangePassword, ResetPassword).
/// BCrypt (including BCrypt.Net-Next 4.0.3 standard mode) truncates password input at 72 UTF-8 bytes;
/// legacy accounts remain able to sign in because Login is not restricted by these creation rules.
/// </summary>
internal static class PasswordPolicy
{
    internal const int MinimumLength = 8;
    internal const int MaxUtf8Bytes = 72;

    internal static bool IsWithinBcryptByteLimit(string? password) =>
        password is not null && Encoding.UTF8.GetByteCount(password) <= MaxUtf8Bytes;
}
