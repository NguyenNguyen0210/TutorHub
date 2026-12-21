using MediatR;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Persistence;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Base for handler-level integration tests: resolves MediatR + a fresh
/// scoped DbContext from the factory. The test process starts from a newly
/// migrated dedicated database; individual tests seed uniquely identified rows.
/// </summary>
public abstract class IntegrationTestBase : IClassFixture<IntegrationWebApplicationFactory>, IDisposable
{
    protected readonly IntegrationWebApplicationFactory Factory;
    protected readonly IServiceScope Scope;
    protected readonly AppDbContext Db;
    protected readonly ISender Sender;
    protected RecordingEmailSender Emails => Scope.ServiceProvider.GetRequiredService<RecordingEmailSender>();

    protected IntegrationTestBase(IntegrationWebApplicationFactory factory)
    {
        IntegrationWebApplicationFactory.EnsureDatabase();
        Factory = factory;
        Scope = factory.Services.CreateScope();
        var provider = Scope.ServiceProvider;
        Db = provider.GetRequiredService<AppDbContext>();
        Sender = provider.GetRequiredService<ISender>();
    }

    /// <summary>
    /// Sends a request in a FRESH scope, mirroring production where each HTTP
    /// request gets its own scope. Never reuse <see cref="Sender"/> across
    /// calls: sharing one scoped DbContext between sends causes cross-talk
    /// (stale tracked entities, phantom relationship fixups) that cannot
    /// happen in production.
    /// </summary>
    protected async Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request)
    {
        using var scope = Factory.Services.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        return await sender.Send(request);
    }

    /// <summary>
    /// Sends a request in a fresh DI scope bound to a specific acting user,
    /// ensuring concurrent dispatches never share a mutable current-user singleton.
    /// </summary>
    protected async Task<TResponse> SendAsAsync<TResponse>(
        Guid userId,
        UserRole role,
        IRequest<TResponse> request,
        Guid? tutorProfileId = null,
        Guid? studentProfileId = null)
    {
        using var scope = Factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TestCurrentUserService>()
            .Set(userId, role, isAuthenticated: true, tutorProfileId, studentProfileId);
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        return await sender.Send(request);
    }

    /// <summary>
    /// Sets the acting user for subsequent handler dispatch. Handlers resolve the
    /// current user from ICurrentUserService instead of command parameters.
    /// </summary>
    protected void SetCurrentUser(
        Guid? userId,
        UserRole? role = null,
        bool isAuthenticated = true,
        Guid? tutorProfileId = null,
        Guid? studentProfileId = null)
    {
        Factory.CurrentUser.Set(userId, role, isAuthenticated, tutorProfileId, studentProfileId);
    }

    public void Dispose()
    {
        Scope.Dispose();
        GC.SuppressFinalize(this);
    }
}
