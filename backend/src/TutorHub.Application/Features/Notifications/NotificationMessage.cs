using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Common.Email;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications.DTOs;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Notifications;

public sealed record NotificationMessage(
    Notification Item, Notice Content, string Email, string FullName, UserRole Role);
