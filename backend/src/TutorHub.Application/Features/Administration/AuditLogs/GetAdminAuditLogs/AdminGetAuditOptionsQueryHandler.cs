using MediatR;
using Microsoft.EntityFrameworkCore;
namespace TutorHub.Application.Features.Administration.AuditLogs.GetAdminAuditLogs;

public class AdminGetAuditOptionsQueryHandler(IAppDbContext context) : IRequestHandler<AdminGetAuditOptionsQuery, AdminAuditOptionsDto>
{
    public async Task<AdminAuditOptionsDto> Handle(AdminGetAuditOptionsQuery request, CancellationToken cancellationToken)
    {
        var entities = await context.AuditLogs.AsNoTracking().Where(a => a.EntityName != "").Select(a => a.EntityName).Distinct().OrderBy(value => value).ToListAsync(cancellationToken);
        var actions = await context.AuditLogs.AsNoTracking().Where(a => a.Action != "").Select(a => a.Action).Distinct().OrderBy(value => value).ToListAsync(cancellationToken);
        return new(entities, actions);
    }
}
