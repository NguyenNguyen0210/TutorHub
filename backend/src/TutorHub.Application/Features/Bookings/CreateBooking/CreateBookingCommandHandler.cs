using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Bookings.CreateBooking;

public class CreateBookingCommandHandler : IRequestHandler<CreateBookingCommand, BookingDto>
{
    private readonly ITransactionLock _transactionLock;
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly ICurrentUserService _currentUserService;

    public CreateBookingCommandHandler(
        IAppDbContext context,
        IClock clock,
        ICurrentUserService currentUserService,
        ITransactionLock transactionLock)
    {
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
        _context = context;
        _clock = clock;
        _currentUserService = currentUserService;
    }

    public async Task<BookingDto> Handle(CreateBookingCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        // 1. Load or lazily create StudentProfile (legacy compatibility).
        // On PostgreSQL, persist the profile before acquiring the StudentProfiles row lock so
        // concurrent requests for a legacy account converge on the same committed StudentProfile.Id
        // via the IX_StudentProfiles_UserId unique constraint.
        var student = await GetOrCreateStudentProfileAsync(userId, cancellationToken);

        // 2. Load Service Offering with TutorProfile.User and Subject
        var service = await _context.Services
            .Include(s => s.TutorProfile).ThenInclude(t => t.User)
            .Include(s => s.Subject)
            .FirstOrDefaultAsync(s => s.Id == request.ServiceId, cancellationToken);

        if (service == null)
        {
            throw new NotFoundException("Service", request.ServiceId);
        }

        // 3. Invariant Validations
        if (service.Status != ServiceStatus.Published)
        {
            throw new BadRequestException("Only published services can be booked.");
        }

        var isTutorApproved = await _context.TutorApplications
            .AnyAsync(a => a.UserId == service.TutorProfile.UserId && a.Status == TutorApplicationStatus.Approved, cancellationToken);

        if (!isTutorApproved)
        {
            throw new BadRequestException("The tutor offering this service is not approved.");
        }

        if (service.TutorProfile.User.Status != AccountStatus.Active)
        {
            throw new ForbiddenException("The tutor's account is currently not active.");
        }

        if (service.Subject == null || !service.Subject.IsActive)
        {
            throw new BadRequestException("The subject for this service is no longer active.");
        }

        var hasActiveTutorSubject = await _context.TutorSubjects
            .AnyAsync(ts => ts.TutorProfileId == service.TutorProfileId
                         && ts.SubjectId == service.SubjectId
                         && ts.IsActive, cancellationToken);

        if (!hasActiveTutorSubject)
        {
            throw new BadRequestException("This tutor is no longer teaching the subject for this service.");
        }

        if (student.UserId == service.TutorProfile.UserId)
        {
            throw new BadRequestException("Tutors cannot book their own services.");
        }

        await using var transaction = await _transactionLock.BeginTransactionAsync(_context, cancellationToken);
        // Lock the StudentProfile row so concurrent booking attempts for this student serialize
        // even when no Holding booking row exists yet (locking an empty Bookings query would not block).
        await _transactionLock.LockRowAsync(
            _context,
            $"SELECT 1 FROM \"StudentProfiles\" WHERE \"Id\" = {student.Id} FOR UPDATE",
            cancellationToken);

        // Read clock AFTER acquiring the row lock so hold expiry checks use the
        // actual decision timestamp rather than a stale pre-wait timestamp.
        var now = _clock.UtcNow;

        // Idempotency (RM13): If an active holding booking already exists for this student and service, return it
        var existingHolding = await _context.Bookings
            .AsNoTracking()
            .FirstOrDefaultAsync(b => b.StudentProfileId == student.Id
                                   && b.ServiceId == service.Id
                                   && b.Status == BookingStatus.Holding
                                   && b.HoldingExpiresAt.HasValue
                                   && b.HoldingExpiresAt.Value > now, cancellationToken);
        if (existingHolding != null)
        {
            if (transaction != null)
                await transaction.CommitAsync(cancellationToken);
            existingHolding.StudentProfile = student;
            existingHolding.TutorProfile = service.TutorProfile;
            existingHolding.Subject = service.Subject;
            return BookingMapper.ToDto(existingHolding, transaction: null);
        }

        // 4. Pure Service Checkout Holding Snapshot (15m expiration lock)
        var booking = new Booking
        {
            Id = Guid.NewGuid(),
            StudentProfileId = student.Id,
            TutorProfileId = service.TutorProfileId,
            SubjectId = service.SubjectId,
            ServiceId = service.Id,
            TotalPrice = service.Price,
            TotalSessions = service.TotalSessions,
            SessionDurationMinutes = service.SessionDurationMinutes,
            HoldingExpiresAt = now.AddMinutes(15),
            CreatedAt = now
        };

        _context.Bookings.Add(booking);
        await _context.SaveChangesAsync(cancellationToken);
        if (transaction != null)
            await transaction.CommitAsync(cancellationToken);

        // centralized mapping (attach loaded navs first).
        booking.StudentProfile = student;
        booking.TutorProfile = service.TutorProfile;
        booking.Subject = service.Subject;
        return BookingMapper.ToDto(booking, transaction: null);
    }

    private async Task<StudentProfile> GetOrCreateStudentProfileAsync(Guid userId, CancellationToken cancellationToken)
    {
        var student = await _context.StudentProfiles
            .Include(s => s.User)
            .FirstOrDefaultAsync(s => s.UserId == userId, cancellationToken);

        if (student != null)
        {
            return student;
        }

        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user == null || user.Role != UserRole.Student)
        {
            throw new ForbiddenException("Only registered students can create bookings.");
        }

        student = new StudentProfile
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            User = user
        };
        _context.StudentProfiles.Add(student);

        if (!_transactionLock.IsPostgres(_context))
        {
            return student;
        }

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
            return student;
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.StudentProfilesUserIdIndex))
        {
            if (_context is DbContext efContext)
            {
                efContext.Entry(student).State = EntityState.Detached;
            }

            return await _context.StudentProfiles
                .Include(s => s.User)
                .FirstAsync(s => s.UserId == userId, cancellationToken);
        }
    }
}
