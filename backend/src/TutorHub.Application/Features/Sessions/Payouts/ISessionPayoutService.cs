using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Reminders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Common.Notifications;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.Services;

namespace TutorHub.Application.Features.Sessions.Payouts;

public interface ISessionPayoutService
{
    Task<int> ProcessDueSessionsAsync(CancellationToken cancellationToken);
}
