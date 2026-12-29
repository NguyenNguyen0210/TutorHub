using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Bookings.CreateBooking;

public class CreateBookingCommandHandler : IRequestHandler<CreateBookingCommand, BookingDto>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly ICurrentUserService _currentUserService;

    public CreateBookingCommandHandler(
        IAppDbContext context,
        IClock clock,
        ICurrentUserService currentUserService)
    {
        _context = context;
        _clock = clock;
        _currentUserService = currentUserService;
    }

    public async Task<BookingDto> Handle(CreateBookingCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        // 1. Load or lazily create StudentProfile (legacy compatibility).
        var student = await GetOrCreateStudentProfileAsync(userId, cancellationToken);
        var now = _clock.UtcNow;

        // 2. Reuse any still-valid holding booking unchanged (RM13).
        var existingHolding = await _context.Bookings
            .AsNoTracking()
            .Include(b => b.TutorProfile).ThenInclude(t => t.User)
            .Include(b => b.Subject)
            .FirstOrDefaultAsync(b => b.StudentProfileId == student.Id
                                   && b.ServiceId == request.ServiceId
                                   && b.Status == BookingStatus.Holding
                                   && b.HoldingExpiresAt.HasValue
                                   && b.HoldingExpiresAt.Value > now, cancellationToken);
        if (existingHolding != null)
        {
            existingHolding.StudentProfile = student;
            return BookingMapper.ToDto(existingHolding, transaction: null);
        }

        // 3. Load service and eligibility data.
        var service = await _context.Services
            .AsNoTracking()
            .Include(s => s.TutorProfile).ThenInclude(t => t.User)
            .Include(s => s.Subject)
            .FirstOrDefaultAsync(s => s.Id == request.ServiceId, cancellationToken);

        if (service == null)
        {
            throw new NotFoundException("Service", request.ServiceId);
        }

        // 4. Invariant Validations
        if (service.Status != ServiceStatus.Published)
        {
            throw new BadRequestException("Only published services can be booked.");
        }

        var isTutorApproved = await _context.TutorApplications
            .AsNoTracking()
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
            .AsNoTracking()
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

        // 5. Pure Service Checkout Holding Snapshot (15m hold)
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

        // Attach non-tracked navs after SaveChanges so EF never attempts to re-insert them.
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
