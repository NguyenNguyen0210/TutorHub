using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace TutorHub.Infrastructure.Persistence;

public static class DatabaseMigrationExtensions
{
    public static async Task MigrateDatabaseOnStartupAsync(this IServiceProvider services, IConfiguration configuration)
    {
        // Compose enables startup migrations. Local host runs can apply them with dotnet ef.
        if (configuration.GetValue<bool>("Database:MigrateOnStartup"))
        {
            using var migrationScope = services.CreateScope();
            var migrationDb = migrationScope.ServiceProvider
                .GetRequiredService<AppDbContext>();
            await migrationDb.Database.MigrateAsync();
        }
    }
}
