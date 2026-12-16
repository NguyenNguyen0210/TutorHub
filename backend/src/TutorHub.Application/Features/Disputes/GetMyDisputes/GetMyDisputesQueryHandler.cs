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
using TutorHub.Application.Features.Disputes.DTOs;

namespace TutorHub.Application.Features.Disputes.GetMyDisputes;

public class GetMyDisputesQueryHandler : IRequestHandler<GetMyDisputesQuery, IReadOnlyList<DisputeDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetMyDisputesQueryHandler(IAppDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<IReadOnlyList<DisputeDto>> Handle(GetMyDisputesQuery request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var disputes = await _context.Disputes
            .AsNoTracking()
            .AsSplitQuery()
            .Include(d => d.Session).ThenInclude(s => s.Enrollment).ThenInclude(e => e.StudentProfile).ThenInclude(p => p.User)
            .Include(d => d.Session).ThenInclude(s => s.Enrollment).ThenInclude(e => e.TutorProfile).ThenInclude(p => p.User)
            .Include(d => d.Session).ThenInclude(s => s.Enrollment).ThenInclude(e => e.Service)
            .Include(d => d.Session).ThenInclude(s => s.Enrollment).ThenInclude(e => e.Subject)
            .Include(d => d.InitiatorUser)
            .Include(d => d.RespondentUser)
            .Include(d => d.Evidences)
            .Include(d => d.Responses).ThenInclude(r => r.AuthorUser)
            .Where(d => d.InitiatorUserId == userId || d.RespondentUserId == userId)
            .OrderByDescending(d => d.CreatedAt)
            .ToListAsync(cancellationToken);

        return disputes.Select(d => new DisputeDto
        {
            Id = d.Id,
            SessionId = d.SessionId,
            SessionNumber = d.Session.SessionNumber,
            EnrollmentId = d.Session.EnrollmentId,
            StudentName = d.Session.Enrollment.StudentProfile.User.FullName,
            StudentAvatarUrl = d.Session.Enrollment.StudentProfile.User.AvatarUrl,
            TutorName = d.Session.Enrollment.TutorProfile.User.FullName,
            TutorAvatarUrl = d.Session.Enrollment.TutorProfile.User.AvatarUrl,
            ServiceTitle = d.Session.Enrollment.Service?.Title ?? string.Empty,
            SubjectName = d.Session.Enrollment.Subject?.Name ?? string.Empty,
            UpdatedAt = d.UpdatedAt,
            InitiatorUserId = d.InitiatorUserId,
            InitiatorName = d.InitiatorUser?.FullName ?? "Unknown",
            RespondentUserId = d.RespondentUserId,
            RespondentName = d.RespondentUser?.FullName ?? "Unknown",
            Reason = d.Reason,
            Description = d.Description,
            Status = d.Status,
            ResolutionDecision = d.ResolutionDecision,
            AdminNotes = d.AdminNotes,
            ResolvedByAdminId = d.ResolvedByAdminId,
            ResolvedAt = d.ResolvedAt,
            HeldAmount = d.HeldAmount,
            HoldType = d.HoldType,
            HoldStatus = d.HoldStatus,
            HeldAt = d.HeldAt,
            CreatedAt = d.CreatedAt,
            Responses = d.Responses.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Select(r => new DisputeResponseDto { Id = r.Id, DisputeId = r.DisputeId, AuthorUserId = r.AuthorUserId, AuthorName = r.AuthorUser.FullName, AuthorRole = r.AuthorUser.Role, Content = r.Content, CreatedAt = r.CreatedAt }).ToList(),
            Evidences = d.Evidences.Select(e => new DisputeEvidenceDto
            {
                Id = e.Id,
                DisputeId = e.DisputeId,
                UploadedByUserId = e.UploadedByUserId,
                ResponseId = e.ResponseId,
                FileName = e.FileName,
                FileUrl = $"/api/v1/disputes/{e.DisputeId}/evidence/{e.Id}/download",
                ContentType = e.ContentType,
                FileSizeBytes = e.FileSizeBytes,
                CreatedAt = e.CreatedAt
            }).ToList()
        }).ToList();
    }
}
