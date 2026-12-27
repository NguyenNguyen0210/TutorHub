using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Notifications;

namespace TutorHub.Application.Features.Notifications.GetUnreadNotificationCount;

public record GetUnreadNotificationCountQuery : IRequest<int>;
