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
using TutorHub.Application.Common.Search;
using TutorHub.Application.Features.Users.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Users.GetAdminUsers;

public class GetAdminUsersQueryHandler : IRequestHandler<GetAdminUsersQuery, PagedResult<AdminUserSummaryDto>>
{
    private readonly IAppDbContext _context;

    public GetAdminUsersQueryHandler(IAppDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<AdminUserSummaryDto>> Handle(GetAdminUsersQuery request, CancellationToken cancellationToken)
    {
        var query = _context.Users.AsNoTracking();

        // 1. Search Filter (FullName, Email, Phone — accent-insensitive)
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            // Term normalization is client-side by design; DB unaccent is authoritative column-side.
            var pattern = "%" + VietnameseSearch.EscapeLikePattern(VietnameseSearch.NormalizeTerm(request.Search)) + "%";
            var isId = Guid.TryParse(request.Search.Trim(), out var id);
            query = query.Where(u => (isId && u.Id == id) ||
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(u.FullName)!.ToLower(), pattern, @"\") ||
                EF.Functions.Like(VietnameseSearch.UnaccentImmutable(u.Email)!.ToLower(), pattern, @"\") ||
                (u.Phone != null && EF.Functions.Like(VietnameseSearch.UnaccentImmutable(u.Phone)!.ToLower(), pattern, @"\")));
        }

        // 2. Role Filter
        if (request.Role.HasValue)
        {
            query = query.Where(u => u.Role == request.Role.Value);
        }

        // 3. Status Filter
        if (request.Status.HasValue)
        {
            query = query.Where(u => u.Status == request.Status.Value);
        }

        var totalCount = await query.CountAsync(cancellationToken);

        // 4. Deterministic Sort & Direct SQL Projection
        var items = await query
            .OrderByDescending(u => u.CreatedAt)
            .ThenBy(u => u.Id)
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(u => new AdminUserSummaryDto(
                u.Id,
                u.Email,
                u.FullName,
                u.Phone,
                u.AvatarUrl,
                u.Role,
                u.Status,
                u.CreatedAt,
                u.TutorApplications
                    .OrderBy(a => a.Status == TutorApplicationStatus.Approved ? 0 : a.Status == TutorApplicationStatus.Pending ? 1 : 2)
                    .ThenByDescending(a => a.SubmittedAt)
                    .Select(a => a.Status.ToString())
                    .FirstOrDefault()
            ))
            .ToListAsync(cancellationToken);

        return new PagedResult<AdminUserSummaryDto>(items, totalCount, request.PageNumber, request.PageSize);
    }
}
