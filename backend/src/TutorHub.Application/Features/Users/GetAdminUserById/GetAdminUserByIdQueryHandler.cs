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
using TutorHub.Application.Features.Reviews.Common;
using TutorHub.Application.Features.Users.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Users.GetAdminUserById;

public class GetAdminUserByIdQueryHandler : IRequestHandler<GetAdminUserByIdQuery, AdminUserDetailDto>
{
    private readonly IAppDbContext _context;

    public GetAdminUserByIdQueryHandler(IAppDbContext context)
    {
        _context = context;
    }

    public async Task<AdminUserDetailDto> Handle(GetAdminUserByIdQuery request, CancellationToken cancellationToken)
    {
        // 1. Basic User Info
        var user = await _context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == request.UserId, cancellationToken);

        if (user == null)
        {
            throw new NotFoundException("User", request.UserId);
        }

        // 2. Tutor Profile Details (if user is Tutor)
        AdminUserTutorProfileDto? tutorProfileDto = null;
        if (user.Role == UserRole.Tutor)
        {
            var tutorProfile = await _context.TutorProfiles
                .AsNoTracking()
                .Include(t => t.TutorSubjects)
                    .ThenInclude(ts => ts.Subject)
                .Include(t => t.User).ThenInclude(u => u.Wallet)
                .FirstOrDefaultAsync(t => t.UserId == user.Id, cancellationToken);

            if (tutorProfile != null)
            {
                var subjects = tutorProfile.TutorSubjects
                    .Select(ts => new AdminUserSubjectDto(ts.SubjectId, ts.Subject.Name))
                    .ToList();

                // Wave 3: progress lives on Session, not Booking.
                var totalCompletedSessions = await _context.Sessions
                    .AsNoTracking()
                    .CountAsync(s => s.Enrollment.TutorProfileId == tutorProfile.Id && s.Status == SessionStatus.Completed, cancellationToken);

                var latestApplication = await _context.TutorApplications
                    .AsNoTracking()
                    .Where(a => a.UserId == user.Id)
                    .OrderBy(a => a.Status == TutorApplicationStatus.Approved ? 0 : a.Status == TutorApplicationStatus.Pending ? 1 : 2)
                    .ThenByDescending(a => a.SubmittedAt)
                    .FirstOrDefaultAsync(cancellationToken);

                var (ratingAvg, totalReviews) = await _context.GetTutorRatingAsync(tutorProfile.Id, cancellationToken);

                tutorProfileDto = new AdminUserTutorProfileDto(
                    Id: tutorProfile.Id,
                    Bio: tutorProfile.Bio,
                    Education: tutorProfile.Education,
                    ExperienceYears: tutorProfile.ExperienceYears,
                    LatestApplicationStatus: latestApplication?.Status.ToString(),
                    RatingAvg: ratingAvg,
                    TotalReviews: totalReviews,
                    WalletBalance: tutorProfile.Wallet?.AvailableBalance,
                    Subjects: subjects,
                    TotalCompletedSessions: totalCompletedSessions
                ) {
                    ApplicationId = latestApplication?.Id,
                    PublishedServices = await _context.Services.AsNoTracking().CountAsync(s => s.TutorProfileId == tutorProfile.Id && s.Status == ServiceStatus.Published, cancellationToken),
                    ActiveEnrollments = await _context.Enrollments.IgnoreQueryFilters().AsNoTracking().CountAsync(e => e.TutorProfileId == tutorProfile.Id && e.Status == EnrollmentStatus.Active, cancellationToken)
                };
            }
        }

        // 3. Student Profile Details (if user is Student)
        AdminUserStudentProfileDto? studentProfileDto = null;
        if (user.Role == UserRole.Student)
        {
            var studentProfile = await _context.StudentProfiles
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.UserId == user.Id, cancellationToken);

            if (studentProfile != null)
            {
                var totalBookingsAsStudent = await _context.Bookings
                    .AsNoTracking()
                    .CountAsync(b => b.StudentProfileId == studentProfile.Id, cancellationToken);

                var totalSpent = await _context.Bookings
                    .AsNoTracking()
                    .Where(b => b.StudentProfileId == studentProfile.Id && b.Status == BookingStatus.Paid)
                    .SumAsync(b => b.TotalPrice, cancellationToken);

                studentProfileDto = new AdminUserStudentProfileDto(
                    TotalBookingsAsStudent: totalBookingsAsStudent,
                    TotalSpent: totalSpent
                );
            }
        }

        // 4. Top 10 Recent Bookings (as student or tutor)
        var recentBookings = await _context.Bookings
            .AsNoTracking()
            .Where(b => b.StudentProfile.UserId == user.Id || b.TutorProfile.UserId == user.Id)
            .OrderByDescending(b => b.CreatedAt)
            .Take(10)
            .Select(b => new AdminUserRecentBookingDto(
                b.Id,
                b.Subject.Name,
                b.StudentProfile.UserId == user.Id ? b.TutorProfile.User.FullName : b.StudentProfile.User.FullName,
                b.Status,
                b.TotalPrice,
                b.TotalSessions,
                b.CreatedAt
            ))
            .ToListAsync(cancellationToken);

        var logs = await _context.AuditLogs.AsNoTracking()
            .Where(a => a.EntityName == "User" && a.EntityId == user.Id.ToString()
                && (a.Action == "USER_SUSPENDED" || a.Action == "USER_BANNED" || a.Action == "USER_UNBANNED" || a.Action == "USER_REACTIVATED"))
            .OrderByDescending(a => a.CreatedAt).Take(50)
            .Select(a => new { a.Action, a.NewValuesJson, AdminName = a.User != null ? a.User.FullName : null, a.CreatedAt }).ToListAsync(cancellationToken);
        var history = logs.Select(a => {
            string? reason = null;
            try { using var json = System.Text.Json.JsonDocument.Parse(a.NewValuesJson ?? "{}");
                if (json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && json.RootElement.TryGetProperty("reason", out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String) reason = value.GetString(); }
            catch (System.Text.Json.JsonException) { }
            return new AdminUserDisciplineDto(a.Action, reason, a.AdminName, a.CreatedAt);
        }).ToList();

        return new AdminUserDetailDto(
            Id: user.Id,
            Email: user.Email,
            FullName: user.FullName,
            Phone: user.Phone,
            AvatarUrl: user.AvatarUrl,
            Role: user.Role,
            Status: user.Status,
            CreatedAt: user.CreatedAt,
            TutorProfile: tutorProfileDto,
            StudentProfile: studentProfileDto,
            RecentBookings: recentBookings
        ) { AccessFailedCount = user.AccessFailedCount, LockoutEndAt = user.LockoutEndAt, DisciplineHistory = history };
    }
}
