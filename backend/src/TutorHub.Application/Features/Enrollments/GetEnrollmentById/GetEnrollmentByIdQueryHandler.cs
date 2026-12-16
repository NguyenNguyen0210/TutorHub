using TutorHub.Application.Features.Enrollments.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Enrollments.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Enrollments.GetEnrollmentById;

public class GetEnrollmentByIdQueryHandler : IRequestHandler<GetEnrollmentByIdQuery, EnrollmentDetailDto>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetEnrollmentByIdQueryHandler(IAppDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<EnrollmentDetailDto> Handle(GetEnrollmentByIdQuery request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();
        var role = _currentUserService.Role;

        var query = role == UserRole.Admin ? _context.Enrollments.IgnoreQueryFilters() : _context.Enrollments;
        var enrollment = await query
            .Include(e => e.StudentProfile).ThenInclude(s => s.User)
            .Include(e => e.TutorProfile).ThenInclude(t => t.User)
            .Include(e => e.Subject)
            .Include(e => e.Service)
            .Include(e => e.Sessions)
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == request.EnrollmentId, cancellationToken);

        if (enrollment == null)
        {
            throw new NotFoundException("Enrollment", request.EnrollmentId);
        }

        // Authorization: Student, Tutor, or Admin
        if (role != UserRole.Admin &&
            enrollment.StudentProfile.UserId != userId &&
            enrollment.TutorProfile.UserId != userId)
        {
            throw new ForbiddenException("You do not have permission to view this enrollment.");
        }

        var totals = await TuitionEntry.From(_context)
            .Where(t => t.BookingId == enrollment.BookingId)
            .GroupBy(t => t.BookingId)
            .Select(g => new { Released = g.Sum(t => t.Released), Refunded = g.Sum(t => t.Refunded) })
            .SingleOrDefaultAsync(cancellationToken);

        return new EnrollmentDetailDto(EnrollmentMapper.ToDto(enrollment, enrollment.Subject?.Name))
        {
            StudentName = enrollment.StudentProfile.User.FullName,
            StudentAvatarUrl = enrollment.StudentProfile.User.AvatarUrl,
            TutorName = enrollment.TutorProfile.User.FullName,
            TutorAvatarUrl = enrollment.TutorProfile.User.AvatarUrl,
            ReleasedAmount = totals?.Released ?? 0m,
            RefundedAmount = totals?.Refunded ?? 0m
        };
    }
}
