using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using TutorHub.Application.Common.Models;

namespace TutorHub.Api.Security;

internal static class AuthRateLimitPolicies
{
    internal const string PasswordReset = "auth-password-reset";
    internal const string AuthSensitive = "auth-sensitive";
}

internal static class ReportRateLimitPolicies
{
    internal const string CreateReport = "create-report";
}

internal static class RateLimitingExtensions
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    internal static IServiceCollection AddPresentationRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(_ => { });

        // Configure lazily from the finalized IConfiguration so environment/test overrides apply.
        services.AddOptions<RateLimiterOptions>()
            .Configure<IConfiguration>((options, configuration) =>
            {
                var passwordResetLimit = Math.Max(1, configuration.GetValue("RateLimiting:PasswordReset:PermitLimit", 10));
                var passwordResetWindowSeconds = Math.Max(1, configuration.GetValue("RateLimiting:PasswordReset:WindowSeconds", 60));

                var authSensitiveLimit = Math.Max(1, configuration.GetValue("RateLimiting:AuthSensitive:PermitLimit", 30));
                var authSensitiveWindowSeconds = Math.Max(1, configuration.GetValue("RateLimiting:AuthSensitive:WindowSeconds", 60));

                var createReportLimit = Math.Max(1, configuration.GetValue("RateLimiting:CreateReport:PermitLimit", 5));
                var createReportWindowSeconds = Math.Max(1, configuration.GetValue("RateLimiting:CreateReport:WindowSeconds", 600));

                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

                options.OnRejected = async (context, cancellationToken) =>
                {
                    if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                    {
                        context.HttpContext.Response.Headers.RetryAfter =
                            Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                    }

                    context.HttpContext.Response.ContentType = "application/json";
                    var payload = ApiResponse<object>.FailureResult(
                        "Quá nhiều yêu cầu. Vui lòng thử lại sau ít phút.",
                        new List<string> { "Quá nhiều yêu cầu. Vui lòng thử lại sau ít phút." },
                        context.HttpContext.TraceIdentifier);

                    await context.HttpContext.Response.WriteAsync(
                        JsonSerializer.Serialize(payload, JsonOptions),
                        cancellationToken);
                };

                options.AddPolicy(AuthRateLimitPolicies.PasswordReset, httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        partitionKey: GetClientPartitionKey(httpContext),
                        factory: _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = passwordResetLimit,
                            Window = TimeSpan.FromSeconds(passwordResetWindowSeconds),
                            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                            QueueLimit = 0,
                            AutoReplenishment = true
                        }));

                options.AddPolicy(AuthRateLimitPolicies.AuthSensitive, httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        partitionKey: GetClientPartitionKey(httpContext),
                        factory: _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = authSensitiveLimit,
                            Window = TimeSpan.FromSeconds(authSensitiveWindowSeconds),
                            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                            QueueLimit = 0,
                            AutoReplenishment = true
                        }));

                options.AddPolicy(ReportRateLimitPolicies.CreateReport, httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        partitionKey: httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
                            ?? httpContext.User.FindFirstValue("sub")
                            ?? GetClientPartitionKey(httpContext),
                        factory: _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = createReportLimit,
                            Window = TimeSpan.FromSeconds(createReportWindowSeconds),
                            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                            QueueLimit = 0,
                            AutoReplenishment = true
                        }));
            });

        return services;
    }

    private static string GetClientPartitionKey(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
