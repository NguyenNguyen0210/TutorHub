using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;

namespace TutorHub.Infrastructure.UnitTests.TestHelpers;

/// <summary>
/// IClock for unit tests. Defaults to the current UTC instant (matching the
/// production SystemClock) so existing time-relative expectations keep working;
/// pass an explicit instant for deterministic scenarios.
/// </summary>
public sealed class StubClock : IClock
{
    public StubClock(DateTime? now = null)
    {
        UtcNow = now ?? DateTime.UtcNow;
    }

    public DateTime UtcNow { get; }

    /// <summary>A fresh clock snapshot; mirrors production "now".</summary>
    public static StubClock Instance => new();
}
