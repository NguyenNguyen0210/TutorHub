using Serilog.Context;

namespace TutorHub.Api.Logging;

public class CorrelationIdMiddleware
{
    private readonly RequestDelegate _next;
    public const string CorrelationIdHeader = "X-Correlation-ID";
    public const int MaxCorrelationIdLength = 100;

    public CorrelationIdMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = ResolveCorrelationId(context.Request.Headers[CorrelationIdHeader].FirstOrDefault());

        context.TraceIdentifier = correlationId;
        context.Response.Headers[CorrelationIdHeader] = correlationId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[CorrelationIdHeader] = correlationId;
            return Task.CompletedTask;
        });

        // Every log emitted downstream carries this validated id.
        using (LogContext.PushProperty("CorrelationId", correlationId))
        {
            await _next(context);
        }
    }

    private static string ResolveCorrelationId(string? rawHeader)
    {
        var candidate = rawHeader?.Trim();
        if (string.IsNullOrEmpty(candidate) || candidate.Length > MaxCorrelationIdLength)
        {
            return Guid.NewGuid().ToString("N");
        }

        foreach (var ch in candidate)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch != '-' && ch != '_' && ch != '.')
            {
                return Guid.NewGuid().ToString("N");
            }
        }

        return candidate;
    }
}
