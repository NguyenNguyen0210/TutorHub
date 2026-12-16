using MediatR;
using Microsoft.EntityFrameworkCore;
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
namespace TutorHub.Application.Features.Administration.AuditLogs.GetAdminAuditLogs;
public record AdminGetAuditOptionsQuery : IRequest<AdminAuditOptionsDto>;
public record AdminAuditOptionsDto(IReadOnlyList<string> Entities, IReadOnlyList<string> Actions);
public class AdminGetAuditOptionsQueryHandler(IAppDbContext context) : IRequestHandler<AdminGetAuditOptionsQuery, AdminAuditOptionsDto>
{
    public async Task<AdminAuditOptionsDto> Handle(AdminGetAuditOptionsQuery request, CancellationToken cancellationToken)
    {
        var entities = await context.AuditLogs.AsNoTracking().Where(a => a.EntityName != "").Select(a => a.EntityName).Distinct().OrderBy(value => value).ToListAsync(cancellationToken);
        var actions = await context.AuditLogs.AsNoTracking().Where(a => a.Action != "").Select(a => a.Action).Distinct().OrderBy(value => value).ToListAsync(cancellationToken);
        return new(entities, actions);
    }
}
