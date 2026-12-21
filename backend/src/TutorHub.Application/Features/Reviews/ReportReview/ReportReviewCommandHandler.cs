using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Reports.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Reviews.ReportReview;

public class ReportReviewCommandHandler : IRequestHandler<ReportReviewCommand, ReportSummaryDto>
{
    private readonly NotificationService _notifications;
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public ReportReviewCommandHandler(
        NotificationService notifications,
        IAppDbContext context, ICurrentUserService currentUserService)
    {
        _notifications = notifications;
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<ReportSummaryDto> Handle(ReportReviewCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var review = await _context.Reviews
            .Include(r => r.Enrollment).ThenInclude(e => e.StudentProfile)
            .FirstOrDefaultAsync(r => r.Id == request.ReviewId, cancellationToken);

        if (review == null)
        {
            throw new NotFoundException("Review", request.ReviewId);
        }

        if (review.IsRemoved)
        {
            throw new ConflictException("Cannot report a review that has already been removed.");
        }

        var reporter = await _context.Users
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

        if (reporter == null)
        {
            throw new NotFoundException("User", userId);
        }

        var reportedUserId = review.Enrollment?.StudentProfile?.UserId;

        // Guard against self-reporting
        if (reportedUserId.HasValue && reportedUserId.Value == userId)
        {
            throw new BadRequestException("You cannot report your own review.");
        }

        // Duplicate report check
        var alreadyReported = await _context.Reports
            .AnyAsync(r => r.TargetId == review.Id.ToString() && r.ReporterUserId == userId && r.Status == ReportStatus.Open, cancellationToken);

        if (alreadyReported)
        {
            throw new ConflictException("You already have an open report for this review.");
        }

        Report report;
        try
        {
            // validated construction lives in the domain.
            report = Report.Create(
                reporterUserId: userId,
                reportType: TrustReportType.ReviewViolation,
                description: $"[Review Violation Report - ReviewId: {review.Id}] {request.Description}",
                bookingId: review.Enrollment?.BookingId,
                reportedUserId: reportedUserId,
                targetId: review.Id.ToString(),
                evidenceUrl: request.EvidenceUrl);
        }
        catch (ArgumentException ex)
        {
            throw new BadRequestException(ex.Message);
        }

        _context.Reports.Add(report);

        IReadOnlyList<NotificationMessage> messages = [];
        if (reportedUserId.HasValue)
        {
            messages = await _notifications.CreateAsync(new TutorHub.Application.Common.Notifications.ReportCreatedNotice(
                report.Id,
                reporter.Id,
                reportedUserId.Value,
                report.Description), cancellationToken);
        }

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
            await _notifications.SendAsync(messages, cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.ReportsBookingReporterIndex))
        {
            throw new ConflictException("You already have an open report for this booking.");
        }

        return new ReportSummaryDto(
            Id: report.Id,
            BookingId: report.BookingId,
            ReportType: report.ReportType,
            ReportedUserId: report.ReportedUserId,
            TargetId: report.TargetId,
            ReporterUserId: report.ReporterUserId,
            ReporterName: reporter.FullName,
            ReporterRole: reporter.Role.ToString(),
            Description: report.Description,
            EvidenceUrl: report.EvidenceUrl,
            Status: report.Status,
            AdminDecision: report.AdminDecision,
            CreatedAt: report.CreatedAt,
            ResolvedAt: report.ResolvedAt
        );
    }
}
