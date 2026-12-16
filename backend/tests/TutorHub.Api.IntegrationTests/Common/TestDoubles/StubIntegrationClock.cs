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

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// IClock for integration tests that exercises real DB time ordering.
/// </summary>
public sealed class StubIntegrationClock : IClock
{
    public static StubIntegrationClock Instance { get; } = new();

    public DateTime UtcNow => DateTime.UtcNow;
}
