using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Common.Security;
using TutorHub.Infrastructure.Authentication;
using TutorHub.Infrastructure.Authentication.Jwt;
using TutorHub.Infrastructure.Authentication.Passwords;
using TutorHub.Infrastructure.Authentication.External;
using TutorHub.Infrastructure.Redis;
using TutorHub.Infrastructure.BackgroundJobs;
using TutorHub.Infrastructure.Email;
using TutorHub.Infrastructure.Idempotency;
using TutorHub.Infrastructure.Messaging.Outbox;
using TutorHub.Infrastructure.Persistence;
using TutorHub.Infrastructure.Persistence.Concurrency;
using TutorHub.Infrastructure.Auditing;
using TutorHub.Infrastructure.Time;
using TutorHub.Infrastructure.Storage.CloudflareR2;
using TutorHub.Infrastructure.Payments.VnPay;

namespace TutorHub.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.AddPersistence(configuration);
        services.AddSingleton<ITransactionLock, PostgresTransactionLock>();

        services.AddTokenServices();
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IPasswordHasher, BcryptPasswordHasher>();
        services.AddSingleton<IPasswordResetOtpStore, PasswordResetOtpStore>();

        services.AddVnPayPayments();
        services.AddR2Storage();
        services.AddScoped<IFileStorage, R2FileStorage>();
        services.AddEmailDelivery(configuration, environment);

        services.AddScoped<IAuditLogService, AuditLogService>();
        services.AddScoped<IIdempotencyStore, DbIdempotencyStore>();

        services.AddSingleton<IGoogleTokenVerifier, GoogleTokenVerifier>();
        services.AddMemoryCache();
        services.AddRedisServices(configuration, environment);

        // All background workers always run inside the API host.
        services.AddHostedService<BookingTimeoutBackgroundService>();
        services.AddHostedService<OutboxDispatcherJob>();
        services.AddHostedService<EmailDeliveryJob>();
        services.AddHostedService<AutoPayoutJob>();
        services.AddHostedService<IdempotencyCleanupJob>();
        services.AddHostedService<RefreshTokenCleanupJob>();

        return services;
    }
}
