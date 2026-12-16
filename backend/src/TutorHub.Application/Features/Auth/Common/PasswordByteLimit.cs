using System.Text;

namespace TutorHub.Application.Features.Auth.Common;

/// <summary>
/// BCrypt (including BCrypt.Net-Next 4.0.3 standard mode) truncates password input
/// at 72 UTF-8 bytes. Enforced on new passwords only (Register, ChangePassword,
/// ResetPassword) so legacy accounts remain able to sign in.
/// </summary>
internal static class PasswordByteLimit
{
    internal const int MaxUtf8Bytes = 72;

    internal static bool IsWithinBcryptByteLimit(string? password) =>
        password is not null && Encoding.UTF8.GetByteCount(password) <= MaxUtf8Bytes;
}
