using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Options;

namespace TutorHub.Application.Features.Sessions.Scheduling;

internal static class SessionSchedulingServiceCollectionExtensions
{
    internal static void AddSessionScheduling(this IServiceCollection services)
    {
        services.AddOptions<SchedulingOptions>()
            .BindConfiguration(SchedulingOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddTransient<ISessionSchedulePolicy, SessionSchedulePolicy>();
    }
}
