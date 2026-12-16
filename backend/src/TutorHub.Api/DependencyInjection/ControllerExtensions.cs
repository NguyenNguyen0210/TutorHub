using System.Text.Json.Serialization;

namespace TutorHub.Api.DependencyInjection;

internal static class ControllerExtensions
{
    internal static void AddPresentationControllers(this IServiceCollection services)
    {
        services.AddControllers()
            .AddJsonOptions(options =>
            {
                options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
            });
    }
}
