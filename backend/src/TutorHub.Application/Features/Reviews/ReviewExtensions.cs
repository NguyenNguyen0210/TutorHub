using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Options;

namespace TutorHub.Application.Features.Reviews;

internal static class EnrollmentReviewsServiceCollectionExtensions
{
    internal static void AddEnrollmentReviews(this IServiceCollection services)
    {
        services.AddOptions<ReviewOptions>()
            .BindConfiguration(ReviewOptions.SectionName)
            .Configure<IConfiguration>((options, config) =>
            {
                var raw = config["Review:WindowDays"] ?? config["ReviewWindowDays"];
                if (int.TryParse(raw, out var parsed) && parsed > 0)
                {
                    options.WindowDays = parsed;
                }
            })
            .ValidateDataAnnotations()
            .ValidateOnStart();
    }
}
