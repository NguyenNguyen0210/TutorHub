using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Features.Reviews.DTOs;

namespace TutorHub.Application.Features.Reviews.AdminModerateReview;

public class AdminModerateReviewCommandHandler : IRequestHandler<AdminModerateReviewCommand, ReviewDto>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IAuditLogService _auditLogService;

    public AdminModerateReviewCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUserService,
        IAuditLogService auditLogService)
    {
        _context = context;
        _currentUserService = currentUserService;
        _auditLogService = auditLogService;
    }

    public async Task<ReviewDto> Handle(AdminModerateReviewCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var review = await _context.Reviews
            .Include(r => r.Enrollment).ThenInclude(e => e.StudentProfile).ThenInclude(s => s.User)
            .Include(r => r.Enrollment).ThenInclude(e => e.TutorProfile).ThenInclude(t => t.User)
            .FirstOrDefaultAsync(r => r.Id == request.ReviewId, cancellationToken);

        if (review == null)
        {
            throw new NotFoundException("Review", request.ReviewId);
        }

        if (review.IsRemoved)
        {
            throw new ConflictException("Review has already been removed by moderation.");
        }

        // Soft moderation domain action; Review.IsRemoved is an EF Core concurrency token so
        // concurrent removals fail with DbUpdateConcurrencyException and roll back the AuditLog too.
        review.RemoveByAdmin(request.Reason, userId);

        await _auditLogService.LogAsync(
            action: "REVIEW_MODERATED",
            entityName: "Review",
            entityId: review.Id.ToString(),
            userId: userId,
            oldValues: new { rating = review.Rating, comment = review.Comment },
            newValues: new { isRemoved = true, reason = request.Reason, moderatedBy = userId },
            cancellationToken: cancellationToken);

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Review has already been removed by moderation.");
        }

        var studentUser = review.Enrollment.StudentProfile.User;
        return ReviewMapper.ToDto(
            review,
            review.Enrollment.TutorProfileId,
            studentUser.Id,
            studentUser.FullName,
            studentUser.AvatarUrl);
    }
}
