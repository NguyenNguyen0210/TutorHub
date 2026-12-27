using MediatR;
using Microsoft.EntityFrameworkCore;
namespace TutorHub.Application.Features.Administration.AuditLogs.GetAdminAuditLogs;

public record AdminAuditOptionsDto(IReadOnlyList<string> Entities, IReadOnlyList<string> Actions);
