namespace TutorHub.Application.Abstractions.Authentication;

public readonly record struct LoginLockoutState(int AccessFailedCount, DateTime? LockoutEndAt)
{
    public static LoginLockoutState None => new(0, null);
    public bool IsLockedOut(DateTime now) => LockoutEndAt.HasValue && LockoutEndAt.Value > now;
}

public interface ILoginLockoutStore
{
    Task<LoginLockoutState> GetStateAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<LoginLockoutState> RecordFailureAsync(Guid userId, int maxFailedAttempts, TimeSpan lockoutDuration, CancellationToken cancellationToken = default);
    Task ResetAsync(Guid userId, CancellationToken cancellationToken = default);
}
