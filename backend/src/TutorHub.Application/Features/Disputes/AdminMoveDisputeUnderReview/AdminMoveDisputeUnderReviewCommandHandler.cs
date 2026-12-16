using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Disputes.DTOs;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Disputes.AdminMoveDisputeUnderReview;

public class AdminMoveDisputeUnderReviewCommandHandler : IRequestHandler<AdminMoveDisputeUnderReviewCommand, DisputeDto>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly ICurrentUserService _currentUserService;
    private readonly IAuditLogService _auditLogService;

    public AdminMoveDisputeUnderReviewCommandHandler(
        IAppDbContext context,
        IClock clock,
        ICurrentUserService currentUserService,
        IAuditLogService auditLogService)
    {
        _context = context;
        _clock = clock;
        _currentUserService = currentUserService;
        _auditLogService = auditLogService;
    }

    public async Task<DisputeDto> Handle(AdminMoveDisputeUnderReviewCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var dispute = await _context.Disputes
            .Include(d => d.Session).ThenInclude(s => s.Enrollment).ThenInclude(e => e.StudentProfile).ThenInclude(sp => sp.User)
            .Include(d => d.Session).ThenInclude(s => s.Enrollment).ThenInclude(e => e.TutorProfile).ThenInclude(tp => tp.User)
            .Include(d => d.InitiatorUser)
            .Include(d => d.RespondentUser)
            .Include(d => d.Evidences)
            .FirstOrDefaultAsync(d => d.Id == request.DisputeId, cancellationToken);

        if (dispute == null)
        {
            throw new NotFoundException(nameof(Dispute), request.DisputeId);
        }

        var previousStatus = dispute.Status;
        var now = _clock.UtcNow;
        dispute.MoveUnderReview(userId, now);

        await _auditLogService.LogAsync(
            action: "DisputeMovedUnderReview",
            entityName: "Dispute",
            entityId: dispute.Id.ToString(),
            userId: userId,
            oldValues: new { Status = previousStatus.ToString() },
            newValues: new { Status = dispute.Status.ToString() },
            cancellationToken: cancellationToken);

        await _context.SaveChangesAsync(cancellationToken);

        return new DisputeDto
        {
            Id = dispute.Id,
            SessionId = dispute.SessionId,
            SessionNumber = dispute.Session.SessionNumber,
            EnrollmentId = dispute.Session.EnrollmentId,
            InitiatorUserId = dispute.InitiatorUserId,
            InitiatorName = dispute.InitiatorUser?.FullName ?? "Unknown",
            RespondentUserId = dispute.RespondentUserId,
            RespondentName = dispute.RespondentUser?.FullName ?? "Unknown",
            Reason = dispute.Reason,
            Description = dispute.Description,
            Status = dispute.Status,
            ResolutionDecision = dispute.ResolutionDecision,
            AdminNotes = dispute.AdminNotes,
            ResolvedByAdminId = dispute.ResolvedByAdminId,
            ResolvedAt = dispute.ResolvedAt,
            HeldAmount = dispute.HeldAmount,
            HoldType = dispute.HoldType,
            HoldStatus = dispute.HoldStatus,
            HeldAt = dispute.HeldAt,
            CreatedAt = dispute.CreatedAt,
            Evidences = dispute.Evidences.Select(e => new DisputeEvidenceDto
            {
                Id = e.Id,
                DisputeId = e.DisputeId,
                UploadedByUserId = e.UploadedByUserId,
                FileName = e.FileName,
                FileUrl = $"/api/v1/disputes/{e.DisputeId}/evidence/{e.Id}/download",
                ContentType = e.ContentType,
                FileSizeBytes = e.FileSizeBytes,
                CreatedAt = e.CreatedAt
            }).ToList()
        };
    }
}
