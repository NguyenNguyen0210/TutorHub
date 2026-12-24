using TutorHub.Application.Abstractions.Realtime;

namespace TutorHub.Api.Realtime;

internal static class RealtimeExtensions
{
    internal static IServiceCollection AddPresentationRealtime(this IServiceCollection services)
    {
        services.AddSignalR();
        services.AddScoped<IRealtimeNotifier, SignalRNotifier>();

        return services;
    }

    internal static void MapRealtimeHubs(this WebApplication app)
    {
        app.MapHub<RealtimeHub>("/hubs/realtime", options => options.CloseOnAuthenticationExpiration = true);
    }
}
