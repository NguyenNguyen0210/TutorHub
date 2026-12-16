using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Options;

namespace TutorHub.Application.Features.Enrollments;

internal static class EnrollmentActivationServiceCollectionExtensions
{
    internal static void AddEnrollmentActivation(this IServiceCollection services)
    {
        services.AddOptions<PlatformFeeOptions>()
            .BindConfiguration(PlatformFeeOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddScoped<IEnrollmentActivationService, EnrollmentActivationService>();
        services.AddScoped<IEnrollmentCancellationService, EnrollmentCancellationService>();
    }
}
