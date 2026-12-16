using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using TutorHub.Api.Logging;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Models;
using TutorHub.Domain.Entities;

namespace TutorHub.Api.Exceptions;

public class GlobalExceptionHandler : IExceptionHandler
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly ILogger<GlobalExceptionHandler> _logger;
    private readonly IHostEnvironment _environment;

    public GlobalExceptionHandler(
        ILogger<GlobalExceptionHandler> logger,
        IHostEnvironment environment)
    {
        _logger = logger;
        _environment = environment;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var traceId = httpContext.TraceIdentifier;

        var (statusCode, message, errors) = exception switch
        {
            AppException appEx => (
                appEx.StatusCode,
                appEx.Message,
                appEx.Errors
            ),
            // Optimistic concurrency conflicts (e.g., PostgreSQL xmin / EF concurrency tokens) map to 409.
            DbUpdateConcurrencyException => (
                HttpStatusCode.Conflict,
                "The record was modified by another operation. Please reload and try again.",
                new List<string> { "The record was modified by another operation. Please reload and try again." }
            ),
            // Domain state guards surface as 409 so expected conflicts never leak as 500.
            InvalidOperationException invalidOp when invalidOp.TargetSite?.DeclaringType?.Assembly == typeof(User).Assembly => (
                HttpStatusCode.Conflict,
                invalidOp.Message,
                new List<string> { invalidOp.Message }
            ),
            // Only Domain-originated ArgumentExceptions map to 400; infra/BCL ArgumentNullException stays 500.
            ArgumentException argEx when argEx.TargetSite?.DeclaringType?.Assembly == typeof(User).Assembly => (
                HttpStatusCode.BadRequest,
                argEx.Message,
                new List<string> { argEx.Message }
            ),
            _ => (
                HttpStatusCode.InternalServerError,
                "An unexpected internal server error occurred.",
                new List<string> {
                    _environment.IsDevelopment()
                        ? (exception.InnerException != null ? $"{exception.Message} -> {exception.InnerException.Message}" : exception.Message)
                        : "An unexpected server error occurred."
                }
            )
        };

        if ((int)statusCode >= 500)
        {
            _logger.LogError(
                exception,
                "Unhandled exception occurred. TraceId: {TraceId}, Message: {Message}",
                traceId,
                exception.Message);
        }
        else
        {
            _logger.LogWarning(
                "Request failed with {StatusCode}. TraceId: {TraceId}, Message: {Message}",
                (int)statusCode,
                traceId,
                message);
        }

        if (!string.IsNullOrWhiteSpace(traceId))
        {
            httpContext.Response.Headers[CorrelationIdMiddleware.CorrelationIdHeader] = traceId;
        }

        httpContext.Response.ContentType = "application/json";
        httpContext.Response.StatusCode = (int)statusCode;

        var response = ApiResponse<object>.FailureResult(message, errors, traceId);

        await httpContext.Response.WriteAsync(
            JsonSerializer.Serialize(response, JsonOptions),
            cancellationToken);

        return true;
    }
}
