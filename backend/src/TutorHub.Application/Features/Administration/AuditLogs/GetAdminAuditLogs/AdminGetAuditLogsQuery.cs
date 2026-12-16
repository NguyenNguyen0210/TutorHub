using MediatR;
using TutorHub.Application.Features.Administration.AuditLogs.DTOs;

namespace TutorHub.Application.Features.Administration.AuditLogs.GetAdminAuditLogs;

public record AdminGetAuditLogsQuery(
    Guid? UserId = null,
    string? EntityName = null,
    string? EntityId = null,
    string? CorrelationId = null,
    DateTime? DateFrom = null,
    DateTime? DateTo = null,
    int PageNumber = 1,
    int PageSize = 20,
    string? Search = null,
    string? Action = null,
    bool OldestFirst = false,
    Guid? LogId = null
) : IRequest<AdminAuditLogListResponseDto>;
