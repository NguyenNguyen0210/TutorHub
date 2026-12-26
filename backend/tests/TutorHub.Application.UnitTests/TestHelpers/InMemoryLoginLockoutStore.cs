using System.Collections.Concurrent;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Time;

namespace TutorHub.Application.UnitTests.TestHelpers;

public sealed class InMemoryLoginLockoutStore : ILoginLockoutStore
{
    private readonly IClock _clock;
    private readonly ConcurrentDictionary<Guid, LoginLockoutState> _states = new();

    public InMemoryLoginLockoutStore(IClock? clock = null)
    {
        _clock = clock ?? StubClock.Instance;
    }

    public void SetState(Guid userId, int accessFailedCount, DateTime? lockoutEndAt = null)
    {
        _states[userId] = new LoginLockoutState(accessFailedCount, lockoutEndAt);
    }

    public Task<LoginLockoutState> GetStateAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (!_states.TryGetValue(userId, out var state))
            return Task.FromResult(LoginLockoutState.None);

        if (state.LockoutEndAt.HasValue && state.LockoutEndAt.Value <= _clock.UtcNow)
            return Task.FromResult(new LoginLockoutState(state.AccessFailedCount, null));

        return Task.FromResult(state);
    }

    public Task<LoginLockoutState> RecordFailureAsync(
        Guid userId,
        int maxFailedAttempts,
        TimeSpan lockoutDuration,
        CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var updated = _states.AddOrUpdate(
            userId,
            _ => maxFailedAttempts <= 1
                ? new LoginLockoutState(0, now.Add(lockoutDuration))
                : new LoginLockoutState(1, null),
            (_, existing) =>
            {
                if (existing.IsLockedOut(now)) return existing;
                var fails = existing.AccessFailedCount + 1;
                return fails >= maxFailedAttempts
                    ? new LoginLockoutState(0, now.Add(lockoutDuration))
                    : new LoginLockoutState(fails, null);
            });

        return Task.FromResult(updated);
    }

    public Task ResetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        _states.TryRemove(userId, out _);
        return Task.CompletedTask;
    }
}
