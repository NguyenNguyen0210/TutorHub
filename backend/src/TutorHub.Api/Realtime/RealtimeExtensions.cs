using Microsoft.AspNetCore.SignalR;
using TutorHub.Application.Abstractions.Realtime;

namespace TutorHub.Api.Realtime;

internal static class RealtimeExtensions
{
    internal static IServiceCollection AddPresentationRealtime(this IServiceCollection services)
    {
        services.AddSingleton<ActiveAccountHubFilter>();
        services.AddSignalR(options =>
        {
            options.AddFilter<ActiveAccountHubFilter>();
        });

        services.AddScoped<INotificationService, SignalRNotificationService>();
        services.AddScoped<IChatNotificationService, SignalRChatNotificationService>();

        return services;
    }

    internal static void MapRealtimeHubs(this WebApplication app)
    {
        app.MapHub<ChatHub>("/hubs/chat", options => options.CloseOnAuthenticationExpiration = true);
        app.MapHub<NotificationHub>("/hubs/notifications", options => options.CloseOnAuthenticationExpiration = true);
    }
}
