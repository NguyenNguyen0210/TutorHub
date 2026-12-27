using MediatR;
using Microsoft.EntityFrameworkCore;
namespace TutorHub.Application.Features.Administration.AuditLogs.GetAdminAuditLogs;

public record AdminGetAuditOptionsQuery : IRequest<AdminAuditOptionsDto>;
