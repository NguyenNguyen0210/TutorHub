using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Common.Models;

namespace TutorHub.Api.Idempotency;

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public class IdempotentAttribute : Attribute, IAsyncActionFilter, IAsyncResourceFilter
{
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        // Model binding consumes non-seekable request streams before action filters run.
        // Buffer here so the fingerprint includes the actual body, not an empty stream.
        context.HttpContext.Request.EnableBuffering();
        await next();
    }

    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const string AltIdempotencyKeyHeader = "X-Idempotency-Key";
    public const string IdempotencyReplayHeader = "Idempotency-Replay";

    /// <summary>
    /// Retention time in hours for the cached response (defaults to 24 hours).
    /// </summary>
    public int ExpirationHours { get; set; } = 24;
    public bool RequireKey { get; set; }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var httpContext = context.HttpContext;

        // Check for idempotency key in headers (optional opt-in)
        if (!httpContext.Request.Headers.TryGetValue(IdempotencyKeyHeader, out var keyVal) &&
            !httpContext.Request.Headers.TryGetValue(AltIdempotencyKeyHeader, out keyVal))
        {
            if (RequireKey)
            {
                context.Result = new BadRequestObjectResult(ApiResponse<object>.FailureResult(
                    "Idempotency-Key header is required for this operation."));
                return;
            }
            await next();
            return;
        }

        var key = keyVal.ToString().Trim();
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
        {
            context.Result = new BadRequestObjectResult(ApiResponse<object>.FailureResult(
                "Idempotency-Key header is invalid. Must be non-empty ASCII up to 128 characters."));
            return;
        }

        Guid? userId = null;
        var sub = httpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (Guid.TryParse(sub, out var parsedUserId))
        {
            userId = parsedUserId;
        }

        var requestHash = await RequestFingerprintHelper.ComputeHashAsync(httpContext.Request, userId, httpContext.RequestAborted);

        var store = httpContext.RequestServices.GetRequiredService<IIdempotencyStore>();

        var acquireResult = await store.TryAcquireAsync(
            key,
            userId,
            httpContext.Request.Path,
            requestHash,
            TimeSpan.FromHours(ExpirationHours),
            httpContext.RequestAborted);

        switch (acquireResult.Status)
        {
            case IdempotencyStatus.InFlight:
                context.Result = new ConflictObjectResult(ApiResponse<object>.FailureResult(
                    acquireResult.ErrorMessage ?? "A request with the same Idempotency-Key is currently in progress. Please retry after it completes.", code: "IDEMPOTENCY_PROCESSING"));
                return;

            case IdempotencyStatus.Failed:
                context.Result = new ConflictObjectResult(ApiResponse<object>.FailureResult(
                    acquireResult.ErrorMessage ?? "A previous request with this Idempotency-Key failed. Please verify the operation outcome and use a new Idempotency-Key to retry.", code: "IDEMPOTENCY_FAILED"));
                return;

            case IdempotencyStatus.PayloadMismatch:
                context.Result = new ObjectResult(ApiResponse<object>.FailureResult(
                    acquireResult.ErrorMessage ?? "Idempotency-Key has already been used with a different request payload.", code: "IDEMPOTENCY_PAYLOAD_MISMATCH"))
                {
                    StatusCode = StatusCodes.Status422UnprocessableEntity
                };
                return;

            case IdempotencyStatus.CachedAvailable:
                httpContext.Response.Headers[IdempotencyKeyHeader] = key;
                httpContext.Response.Headers[IdempotencyReplayHeader] = "true";
                context.Result = new ContentResult
                {
                    StatusCode = acquireResult.CachedStatusCode ?? StatusCodes.Status200OK,
                    ContentType = acquireResult.CachedContentType ?? "application/json; charset=utf-8",
                    Content = acquireResult.CachedResponseBody ?? string.Empty
                };
                return;

            case IdempotencyStatus.Acquired:
            default:
                break;
        }

        httpContext.Response.Headers[IdempotencyKeyHeader] = key;

        ActionExecutedContext executedContext;
        try
        {
            executedContext = await next();
        }
        catch (Exception)
        {
            await store.ReleaseFailedAsync(key, userId, CancellationToken.None);
            throw;
        }

        if (executedContext.Exception != null && !executedContext.ExceptionHandled)
        {
            await store.ReleaseFailedAsync(key, userId, CancellationToken.None);
            return;
        }

        await SaveResponseAsync(store, key, userId, executedContext, httpContext);
    }

    private static async Task SaveResponseAsync(
        IIdempotencyStore store,
        string key,
        Guid? userId,
        ActionExecutedContext executedContext,
        HttpContext httpContext)
    {
        int statusCode = StatusCodes.Status200OK;
        string contentType = "application/json; charset=utf-8";
        string responseBody = string.Empty;

        if (executedContext.Result is ObjectResult objectResult)
        {
            statusCode = objectResult.StatusCode ?? StatusCodes.Status200OK;
            if (objectResult.Value != null)
            {
                var jsonOptions = httpContext.RequestServices.GetService<IOptions<JsonOptions>>()?.Value?.JsonSerializerOptions
                    ?? new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
                responseBody = JsonSerializer.Serialize(objectResult.Value, jsonOptions);
            }
        }
        else if (executedContext.Result is ContentResult contentResult)
        {
            statusCode = contentResult.StatusCode ?? StatusCodes.Status200OK;
            contentType = contentResult.ContentType ?? contentType;
            responseBody = contentResult.Content ?? string.Empty;
        }
        else if (executedContext.Result is StatusCodeResult statusCodeResult)
        {
            statusCode = statusCodeResult.StatusCode;
        }
        else
        {
            statusCode = httpContext.Response.StatusCode;
        }

        await store.SaveCompletedAsync(key, userId, statusCode, contentType, responseBody, CancellationToken.None);
    }
}
