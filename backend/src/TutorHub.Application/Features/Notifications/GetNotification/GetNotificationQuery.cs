using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Features.Notifications.DTOs;

namespace TutorHub.Application.Features.Notifications.GetNotification;

public record GetNotificationQuery(Guid Id) : IRequest<NotificationDto>;
