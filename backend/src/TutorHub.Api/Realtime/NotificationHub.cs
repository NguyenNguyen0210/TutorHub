using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using TutorHub.Application.Abstractions.Realtime;

namespace TutorHub.Api.Realtime;

// SignalR's DefaultUserIdProvider maps Context.UserIdentifier from ClaimTypes.NameIdentifier
// (emitted as User.Id by JwtService), so Clients.User(userId.ToString()) routes to all tabs
// and nodes for that user without managing manual user_{id} groups.
[Authorize]
public class NotificationHub : Hub<INotificationClient>
{
}
