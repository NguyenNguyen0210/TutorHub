namespace TutorHub.Domain.Enums;

public enum RevocationReason
{
    Rotated,
    LoggedOut,
    PasswordChanged,
    AccountDisabled,
    TokenReuseDetected
}
