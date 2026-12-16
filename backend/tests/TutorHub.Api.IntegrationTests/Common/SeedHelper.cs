using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Persistence;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Minimal entity seeding with unique identifiers per test (no cleanup needed).
/// </summary>
public static class SeedHelper
{
    public const string DemoPasswordHash = "$2a$12$RgC9Ej9dMFD5/9UMFkiuIeJrkHgQZ.zJ.ptOq6Jr5ppPBraS3kCR.";
    public static async Task<(User TutorUser, TutorProfile Tutor, User Admin)> SeedTutorWithWalletAsync(
        AppDbContext db,
        decimal availableBalance = 1_000_000m,
        CancellationToken ct = default)
    {
        var tutorUser = new User
        {
            Id = Guid.NewGuid(),
            Email = $"tutor.{Guid.NewGuid():N}@test.local",
            PasswordHash = DemoPasswordHash,
            FullName = "Integration Tutor",
            Role = UserRole.Tutor,
            Status = AccountStatus.Active,
            CreatedAt = DateTime.UtcNow
        };

        var admin = new User
        {
            Id = Guid.NewGuid(),
            Email = $"admin.{Guid.NewGuid():N}@test.local",
            PasswordHash = DemoPasswordHash,
            FullName = "Integration Admin",
            Role = UserRole.Admin,
            Status = AccountStatus.Active,
            CreatedAt = DateTime.UtcNow
        };

        var tutor = new TutorProfile
        {
            Id = Guid.NewGuid(),
            UserId = tutorUser.Id,
            User = tutorUser,
            Bio = "Integration bio",
            Education = "Integration edu",
            ExperienceYears = 3,
        };

        var now = DateTime.UtcNow;
        var wallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = tutorUser.Id,
            TutorProfileId = tutor.Id,
            CreatedAt = now,
            UpdatedAt = now
        };
        if (availableBalance > 0) wallet.CreditAvailable(availableBalance, now);

        db.Users.AddRange(tutorUser, admin);
        db.TutorProfiles.Add(tutor);
        db.Wallets.Add(wallet);
        await db.SaveChangesAsync(ct);

        return (tutorUser, tutor, admin);
    }

    public static async Task<(User StudentUser, StudentProfile Student, Service Service)> SeedMarketplaceAsync(
        AppDbContext db,
        TutorProfile tutor,
        Guid? reviewedByAdminId = null,
        CancellationToken ct = default)
    {
        var studentUser = new User
        {
            Id = Guid.NewGuid(),
            Email = $"student.{Guid.NewGuid():N}@test.local",
            PasswordHash = DemoPasswordHash,
            FullName = "Integration Student",
            Role = UserRole.Student,
            Status = AccountStatus.Active,
            CreatedAt = DateTime.UtcNow
        };

        var student = new StudentProfile
        {
            Id = Guid.NewGuid(),
            UserId = studentUser.Id,
            User = studentUser
        };

        var category = new Category
        {
            Id = Guid.NewGuid(),
            Name = $"Cat {Guid.NewGuid():N}",
            IsActive = true
        };

        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            Name = $"Subject {Guid.NewGuid():N}",
            CategoryId = category.Id,
            Category = category,
            IsActive = true
        };

        var application = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = tutor.UserId,
            Bio = "Integration bio",
            Education = "Integration edu",
            ExperienceYears = 3,
            SubmittedAt = DateTime.UtcNow
        };
        application.Approve(reviewedByAdminId ?? Guid.NewGuid());

        var tutorSubject = new TutorSubject
        {
            TutorProfileId = tutor.Id,
            SubjectId = subject.Id,
            IsActive = true
        };

        var service = new Service
        {
            Id = Guid.NewGuid(),
            TutorProfileId = tutor.Id,
            SubjectId = subject.Id,
            Title = "Integration Package",
            Description = "Integration package description",
            TotalSessions = 3,
            SessionDurationMinutes = 60,
            Price = 900_000m,
            CreatedAt = DateTime.UtcNow
        };
        service.Publish();

        db.Users.Add(studentUser);
        db.StudentProfiles.Add(student);
        db.Categories.Add(category);
        db.Subjects.Add(subject);
        db.TutorSubjects.Add(tutorSubject);
        db.TutorApplications.Add(application);
        db.Services.Add(service);
        await db.SaveChangesAsync(ct);

        return (studentUser, student, service);
    }

    public static async Task CompleteAndReleasePayoutAsync(AppDbContext db, Session session, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var gross = session.SessionPrice;
        var commissionRate = session.Enrollment.PlatformFeeRate;
        var (commissionAmount, netPayout) = TutorHub.Domain.Services.PlatformFeeCalculator.SplitGross(gross, commissionRate);

        var wallet = await db.Wallets.FirstAsync(w => w.TutorProfileId == session.Enrollment.TutorProfileId, ct);
        if (session.Status == SessionStatus.Unscheduled || session.Status == SessionStatus.Scheduled)
        {
            session.Schedule(now.AddHours(-15), now.AddHours(-14));
            session.TryStartGracePeriod(now.AddHours(-13), TimeSpan.FromHours(12));
        }
        session.AutoComplete(now);
        session.Enrollment.RecordCompletedSession(session.Id);

        wallet.DebitPending(gross, now);
        wallet.CreditAvailable(netPayout, now);

        var payoutTx = Transaction.CreatePayout(
            bookingId: session.Enrollment.BookingId,
            sessionId: session.Id,
            disputeId: null,
            gross: gross,
            feeRate: commissionRate,
            feeAmount: commissionAmount,
            netPayout: netPayout,
            paymentGatewayRef: $"AutoPayout-{session.Id:N}",
            now: now);

        db.Transactions.Add(payoutTx);
        await db.SaveChangesAsync(ct);
    }
}
