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
using TutorHub.Application.Features.Enrollments.DTOs;
using TutorHub.Domain.Enums;
using TutorHub.Application.Common.Search;

namespace TutorHub.Application.Features.Enrollments.GetMyEnrollments;

public class GetMyEnrollmentsQueryHandler : IRequestHandler<GetMyEnrollmentsQuery, PagedResult<EnrollmentSummaryDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetMyEnrollmentsQueryHandler(IAppDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<PagedResult<EnrollmentSummaryDto>> Handle(GetMyEnrollmentsQuery request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();
        var role = _currentUserService.Role;

        // Archived packages must not hide historical contracts from administrators.
        var query = role == UserRole.Admin ? _context.Enrollments.IgnoreQueryFilters().AsNoTracking() : _context.Enrollments.AsNoTracking();

        if (role == UserRole.Student)
        {
            query = query.Where(e => e.StudentProfile.UserId == userId);
        }
        else if (role == UserRole.Tutor)
        {
            query = query.Where(e => e.TutorProfile.UserId == userId);
        }

        if (request.Status.HasValue)
        {
            query = query.Where(e => e.Status == request.Status.Value);
        }

        if (request.ParticipantUserId.HasValue)
            query = query.Where(e => e.StudentProfile.UserId == request.ParticipantUserId || e.TutorProfile.UserId == request.ParticipantUserId);
        if (request.ServiceId.HasValue) query = query.Where(e => e.ServiceId == request.ServiceId);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            var pattern = "%" + VietnameseSearch.EscapeLikePattern(VietnameseSearch.NormalizeTerm(term)) + "%";
            var isId = Guid.TryParse(term, out var id);
            query = query.Where(e => (isId && (e.Id == id || e.BookingId == id || e.ServiceId == id))
                || EF.Functions.Like(VietnameseSearch.UnaccentImmutable(e.StudentProfile.User.FullName)!.ToLower(), pattern, @"\")
                || EF.Functions.Like(VietnameseSearch.UnaccentImmutable(e.TutorProfile.User.FullName)!.ToLower(), pattern, @"\")
                || (e.Service != null && EF.Functions.Like(VietnameseSearch.UnaccentImmutable(e.Service.Title)!.ToLower(), pattern, @"\")));
        }

        var totalCount = await query.CountAsync(cancellationToken);

        var pageNumber = request.PageNumber < 1 ? 1 : request.PageNumber;
        var pageSize = request.PageSize < 1 ? 10 : (request.PageSize > 100 ? 100 : request.PageSize);

        var items = await query.OrderByDescending(e => e.CreatedAt)
            .ThenByDescending(e => e.Id)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .Select(e => new EnrollmentSummaryDto(
                e.Id,
                e.BookingId,
                e.StudentProfileId,
                e.StudentProfile.User.FullName,
                e.StudentProfile.User.Email,
                e.TutorProfileId,
                e.TutorProfile.User.FullName,
                e.TutorProfile.User.Email,
                e.ServiceId,
                e.Service != null ? e.Service.Title : string.Empty,
                e.SubjectId,
                e.Subject != null ? e.Subject.Name : string.Empty,
                e.TotalPrice,
                e.TotalSessions,
                e.Sessions.Count(s => s.Status == SessionStatus.Completed), // Server-side SQL COUNT
                e.SessionDurationMinutes,
                e.Status,
                e.CreatedAt,
                e.CompletedAt,
                e.CancelledAt,
                e.TutorProfile.User.AvatarUrl,
                e.TutorProfile.UserId,
                e.Sessions.Where(s => s.IsPayoutReleased).Sum(s => (decimal?)s.SessionPrice) ?? 0,
                _context.Transactions.Where(t => t.BookingId == e.BookingId
                    && t.Type == TransactionType.StudentRefund
                    && (t.Status == TransactionStatus.Succeeded || t.Status == TransactionStatus.Refunded))
                    .Sum(t => (decimal?)t.Amount) ?? 0,
                e.StudentProfile.UserId,
                e.StudentProfile.User.AvatarUrl
            ))
            .ToListAsync(cancellationToken);

        return new PagedResult<EnrollmentSummaryDto>(items, totalCount, pageNumber, pageSize);
    }
}
