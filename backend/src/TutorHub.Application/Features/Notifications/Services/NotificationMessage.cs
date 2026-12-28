using TutorHub.Application.Common.Notifications;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Notifications;

public sealed record NotificationMessage(
    Notification Item, Notice Content, string Email, string FullName, UserRole Role);
