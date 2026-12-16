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
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Reports.DTOs;

namespace TutorHub.Application.Features.Reports.GetMyReports;

public class GetMyReportsQueryHandler : IRequestHandler<GetMyReportsQuery, PagedResult<UserReportDetailDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetMyReportsQueryHandler(IAppDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<PagedResult<UserReportDetailDto>> Handle(GetMyReportsQuery request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var query = _context.Reports
            .AsNoTracking()
            .Where(r => r.ReporterUserId == userId);

        if (request.ReportId.HasValue)
            query = query.Where(r => r.Id == request.ReportId.Value);

        var totalCount = await query.CountAsync(cancellationToken);
        var pageNumber = request.PageNumber < 1 ? 1 : request.PageNumber;
        var pageSize = request.PageSize < 1 ? 10 : (request.PageSize > 50 ? 50 : request.PageSize);

        var items = await query
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .Select(r => new UserReportDetailDto(
                r.Id,
                r.BookingId,
                r.ReportType,
                r.ReportedUserId,
                r.TargetId,
                r.Description,
                r.EvidenceUrl,
                r.Status,
                r.AdminDecision,
                r.Resolution,
                r.CreatedAt,
                r.ResolvedAt
            ))
            .ToListAsync(cancellationToken);

        return new PagedResult<UserReportDetailDto>(
            items,
            totalCount,
            pageNumber,
            pageSize
        );
    }
}
