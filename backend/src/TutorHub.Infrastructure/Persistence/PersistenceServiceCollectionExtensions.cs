using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Infrastructure.HealthChecks;
using TutorHub.Infrastructure.Persistence;
using TutorHub.Infrastructure.Redis;

namespace TutorHub.Infrastructure.Persistence;

internal static class PersistenceServiceCollectionExtensions
{
    internal static void AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(
                configuration.GetConnectionString("DefaultConnection"),
                npgsql => npgsql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName)));

        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>("database", tags: [HealthCheckTags.Ready]);
    }
}
