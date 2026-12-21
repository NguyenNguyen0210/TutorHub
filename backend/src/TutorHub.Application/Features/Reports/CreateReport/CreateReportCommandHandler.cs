using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Reports.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Reports.CreateReport;

public class CreateReportCommandHandler : IRequestHandler<CreateReportCommand, ReportSummaryDto>
{
    private readonly NotificationService _notifications;
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public CreateReportCommandHandler(
        NotificationService notifications,
        IAppDbContext context, ICurrentUserService currentUserService)
    {
        _notifications = notifications;
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<ReportSummaryDto> Handle(CreateReportCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var booking = await _context.Bookings
            .Include(b => b.StudentProfile).ThenInclude(s => s.User)
            .Include(b => b.TutorProfile).ThenInclude(t => t.User)
            .FirstOrDefaultAsync(b => b.Id == request.BookingId, cancellationToken);

        if (booking == null)
        {
            throw new NotFoundException("Booking", request.BookingId);
        }

        // 1. Check user participation in booking
        bool isStudent = booking.StudentProfile.UserId == userId;
        bool isTutor = booking.TutorProfile.UserId == userId;

        if (!isStudent && !isTutor)
        {
            throw new ForbiddenException("You do not have permission to report this booking.");
        }

        // 2. Check booking eligibility (Wave 3: anything except an unpaid Holding
        // can be reported; learning progress lives on Enrollment).
        if (booking.Status == BookingStatus.Holding)
        {
            throw new BadRequestException("Reports can only be created for paid or cancelled bookings.");
        }

        // 3. Application-level check for duplicate report
        var alreadyReported = await _context.Reports
            .AnyAsync(r => r.BookingId == request.BookingId && r.ReporterUserId == userId && r.Status == ReportStatus.Open, cancellationToken);

        if (alreadyReported)
        {
            throw new ConflictException("You already have an open report for this booking.");
        }

        var reporterUser = isStudent ? booking.StudentProfile.User : booking.TutorProfile.User;
        var reporterRole = isStudent ? "Student" : "Tutor";

        var targetUserId = isStudent ? booking.TutorProfile.UserId : booking.StudentProfile.UserId;

        Report report;
        try
        {
            // validated construction lives in the domain.
            report = Report.Create(
                reporterUserId: userId,
                reportType: TrustReportType.UserConduct,
                description: request.Description,
                bookingId: booking.Id,
                reportedUserId: targetUserId,
                targetId: booking.Id.ToString(),
                evidenceUrl: request.EvidenceUrl);
        }
        catch (ArgumentException ex)
        {
            throw new BadRequestException(ex.Message);
        }

        _context.Reports.Add(report);

        var messages = await _notifications.CreateAsync(new ReportCreatedNotice(
            report.Id,
            userId,
            targetUserId,
            report.Description), cancellationToken);

        // 4. Save changes with Unique Constraint protection
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
            await _notifications.SendAsync(messages, cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.ReportsBookingReporterIndex))
        {
            throw new ConflictException("You have already submitted a report for this booking.");
        }

        return new ReportSummaryDto(
            Id: report.Id,
            BookingId: report.BookingId,
            ReportType: report.ReportType,
            ReportedUserId: report.ReportedUserId,
            TargetId: report.TargetId,
            ReporterUserId: report.ReporterUserId,
            ReporterName: reporterUser?.FullName ?? string.Empty,
            ReporterRole: reporterRole,
            Description: report.Description,
            EvidenceUrl: report.EvidenceUrl,
            Status: report.Status,
            AdminDecision: report.AdminDecision,
            CreatedAt: report.CreatedAt,
            ResolvedAt: report.ResolvedAt
        );
    }
}
