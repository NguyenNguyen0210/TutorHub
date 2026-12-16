using System.Text.Json;
using Microsoft.AspNetCore.Http;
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
using TutorHub.Domain.Entities;

namespace TutorHub.Infrastructure.Auditing;

public class AuditLogService : IAuditLogService
{
    private readonly IAppDbContext _context;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IClock _clock;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public AuditLogService(IAppDbContext context, IHttpContextAccessor httpContextAccessor, IClock clock)
    {
        _context = context;
        _httpContextAccessor = httpContextAccessor;
        _clock = clock;
    }

    public Task LogAsync(
        string action,
        string entityName,
        string entityId,
        Guid? userId = null,
        object? oldValues = null,
        object? newValues = null,
        string? correlationId = null,
        string? ipAddress = null,
        string? userAgent = null,
        CancellationToken cancellationToken = default)
    {
        var httpContext = _httpContextAccessor.HttpContext;

        var effectiveCorrelationId = !string.IsNullOrWhiteSpace(correlationId)
            ? correlationId.Trim()
            : (!string.IsNullOrWhiteSpace(httpContext?.TraceIdentifier)
                ? httpContext.TraceIdentifier.Trim()
                : Guid.NewGuid().ToString("N"));

        if (effectiveCorrelationId.Length > 100)
        {
            effectiveCorrelationId = effectiveCorrelationId[..100];
        }

        var effectiveIp = ipAddress ?? httpContext?.Connection?.RemoteIpAddress?.ToString();
        var effectiveUserAgent = userAgent ?? httpContext?.Request?.Headers["User-Agent"].ToString();

        var oldJson = oldValues != null ? (oldValues is string s1 ? s1 : JsonSerializer.Serialize(oldValues, JsonOptions)) : null;
        var newJson = newValues != null ? (newValues is string s2 ? s2 : JsonSerializer.Serialize(newValues, JsonOptions)) : null;

        var log = new AuditLog
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Action = action,
            EntityName = entityName,
            EntityId = entityId,
            OldValuesJson = oldJson,
            NewValuesJson = newJson,
            CorrelationId = effectiveCorrelationId,
            IpAddress = effectiveIp?.Length > 45 ? effectiveIp[..45] : effectiveIp,
            UserAgent = effectiveUserAgent?.Length > 500 ? effectiveUserAgent[..500] : effectiveUserAgent,
            CreatedAt = _clock.UtcNow
        };

        _context.AuditLogs.Add(log);
        return Task.CompletedTask;
    }
}
