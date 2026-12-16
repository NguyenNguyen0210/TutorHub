using System.Diagnostics;
using MediatR;
using Microsoft.Extensions.Logging;

namespace TutorHub.Application.Common.Behaviors;

/// <summary>
/// Attaches the current MediatR request name as the <c>UseCase</c> log scope
/// and records execution duration without destructuring request or response payloads.
/// </summary>
public sealed class LoggingBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public const double SlowUseCaseThresholdMs = 1000.0;

    private readonly ILogger<LoggingBehavior<TRequest, TResponse>> _logger;

    public LoggingBehavior(ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    {
        _logger = logger;
    }

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        var requestName = typeof(TRequest).Name;
        using var scope = _logger.BeginScope(new Dictionary<string, object>
        {
            ["UseCase"] = requestName
        });

        var startTimestamp = Stopwatch.GetTimestamp();
        _logger.LogDebug("Executing {UseCase}", requestName);

        try
        {
            return await next();
        }
        finally
        {
            var elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            if (elapsedMs > SlowUseCaseThresholdMs)
            {
                _logger.LogWarning(
                    "Slow use case {UseCase} completed in {ElapsedMs:0.00} ms",
                    requestName,
                    elapsedMs);
            }
            else
            {
                _logger.LogDebug(
                    "Executed {UseCase} in {ElapsedMs:0.00} ms",
                    requestName,
                    elapsedMs);
            }
        }
    }
}
