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
using TutorHub.Application.Features.Reports.DTOs;
using TutorHub.Application.Features.Bookings.DTOs;

namespace TutorHub.Application.Features.Reports.GetAdminReportById;

public class GetAdminReportByIdQueryHandler : IRequestHandler<GetAdminReportByIdQuery, AdminReportDetailDto>
{
    private readonly IAppDbContext _context;

    public GetAdminReportByIdQueryHandler(IAppDbContext context)
    {
        _context = context;
    }

    public async Task<AdminReportDetailDto> Handle(GetAdminReportByIdQuery request, CancellationToken cancellationToken)
    {
        var report = await _context.Reports
            .AsNoTracking()
            .Include(r => r.ReporterUser)
            .Include(r => r.ReportedUser)
            .Include(r => r.ResolvedByAdmin)
            .Include(r => r.Booking).ThenInclude(b => b!.StudentProfile).ThenInclude(s => s.User)
            .Include(r => r.Booking).ThenInclude(b => b!.TutorProfile).ThenInclude(t => t.User)
            .Include(r => r.Booking).ThenInclude(b => b!.Subject)
            .FirstOrDefaultAsync(r => r.Id == request.Id, cancellationToken);

        if (report == null)
        {
            throw new NotFoundException("Report", request.Id);
        }

        var booking = report.Booking;
        var studentUser = booking?.StudentProfile?.User;
        var tutorUser = booking?.TutorProfile?.User;

        var reporterRole = report.ReporterUserId == studentUser?.Id ? "Student" : (report.ReporterUserId == tutorUser?.Id ? "Tutor" : (report.ReporterUser?.Role.ToString() ?? "User"));

        BookingSummaryDto? bookingSummary = null;
        if (booking != null)
        {
            bookingSummary = new BookingSummaryDto(
                Id: booking.Id,
                StudentProfileId: booking.StudentProfileId,
                StudentName: studentUser?.FullName ?? string.Empty,
                TutorProfileId: booking.TutorProfileId,
                TutorName: tutorUser?.FullName ?? string.Empty,
                SubjectId: booking.SubjectId,
                SubjectName: booking.Subject?.Name ?? string.Empty,
                ServiceId: booking.ServiceId,
                TotalPrice: booking.TotalPrice,
                TotalSessions: booking.TotalSessions,
                Status: booking.Status,
                CreatedAt: booking.CreatedAt
            );
        }

        return new AdminReportDetailDto(
            Id: report.Id,
            BookingId: report.BookingId,
            ReportType: report.ReportType,
            ReportedUserId: report.ReportedUserId,
            ReportedUserName: report.ReportedUser?.FullName,
            ReportedUserEmail: report.ReportedUser?.Email,
            TargetId: report.TargetId,
            ReporterUserId: report.ReporterUserId,
            ReporterName: report.ReporterUser?.FullName ?? string.Empty,
            ReporterRole: reporterRole,
            Description: report.Description,
            EvidenceUrl: report.EvidenceUrl,
            Status: report.Status,
            AdminDecision: report.AdminDecision,
            Resolution: report.Resolution,
            ResolvedByAdminId: report.ResolvedByAdminId,
            ResolvedByAdminName: report.ResolvedByAdmin?.FullName,
            CreatedAt: report.CreatedAt,
            ResolvedAt: report.ResolvedAt,
            Booking: bookingSummary,
            StudentName: studentUser?.FullName,
            StudentEmail: studentUser?.Email,
            StudentPhone: studentUser?.Phone,
            TutorName: tutorUser?.FullName,
            TutorEmail: tutorUser?.Email,
            TutorPhone: tutorUser?.Phone
        );
    }
}
