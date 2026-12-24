using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using TutorHub.Application.Abstractions.Realtime;

namespace TutorHub.Api.Realtime;

/// <summary>
/// Server-push SignalR hub delivering notifications and chat messages via Clients.User/Users.
/// </summary>
[Authorize]
public class RealtimeHub : Hub<IRealtimeClient>
{
}
