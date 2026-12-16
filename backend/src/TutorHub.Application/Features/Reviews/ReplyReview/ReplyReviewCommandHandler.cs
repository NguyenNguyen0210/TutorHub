using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Exceptions;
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
using TutorHub.Application.Features.Reviews.DTOs;

namespace TutorHub.Application.Features.Reviews.ReplyReview;

public class ReplyReviewCommandHandler : IRequestHandler<ReplyReviewCommand, ReviewDto>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IServiceDetailCacheService _serviceCache;

    public ReplyReviewCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUserService,
        IServiceDetailCacheService? serviceCache = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _serviceCache = serviceCache ?? NoOpServiceDetailCacheService.Instance;
    }

    public async Task<ReviewDto> Handle(ReplyReviewCommand request, CancellationToken cancellationToken)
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

        // 1. Authorization Guard: Only the Tutor belonging to this Enrollment can reply
        if (review.Enrollment.TutorProfile.UserId != userId)
        {
            throw new ForbiddenException("You do not have permission to reply to this review.");
        }

        // 2. Removal State Guard
        if (review.IsRemoved)
        {
            throw new ConflictException("Cannot reply to a review that has been removed.");
        }

        // 3. Apply reply via domain method
        review.SetTutorReply(request.Reply);
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Cannot reply to a review that has been removed.");
        }
        await _serviceCache.InvalidateServiceDetailAsync(review.Enrollment.ServiceId, cancellationToken);

        var studentUser = review.Enrollment.StudentProfile.User;
        // centralized mapping.
        return ReviewMapper.ToDto(
            review,
            review.Enrollment.TutorProfileId,
            studentUser.Id,
            studentUser.FullName,
            studentUser.AvatarUrl);
    }
}
