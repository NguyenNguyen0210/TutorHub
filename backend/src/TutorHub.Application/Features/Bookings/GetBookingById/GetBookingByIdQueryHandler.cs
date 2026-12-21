using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Bookings.GetBookingById;

public class GetBookingByIdQueryHandler : IRequestHandler<GetBookingByIdQuery, BookingDto>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetBookingByIdQueryHandler(IAppDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<BookingDto> Handle(GetBookingByIdQuery request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();
        var role = _currentUserService.Role;

        var query = role == UserRole.Admin ? _context.Bookings.IgnoreQueryFilters() : _context.Bookings;
        var booking = await query
            .AsNoTracking()
            .Include(b => b.StudentProfile).ThenInclude(s => s.User)
            .Include(b => b.TutorProfile).ThenInclude(t => t.User)
            .Include(b => b.Subject)
            .FirstOrDefaultAsync(b => b.Id == request.BookingId, cancellationToken);

        if (booking == null)
        {
            throw new NotFoundException("Booking", request.BookingId);
        }

        // Resource Authorization Check before querying payment transaction data
        var isOwner = (role == UserRole.Student && booking.StudentProfile.UserId == userId) ||
                      (role == UserRole.Tutor && booking.TutorProfile.UserId == userId) ||
                      (role == UserRole.Admin);

        if (!isOwner)
        {
            throw new ForbiddenException("You do not have permission to view this booking.");
        }

        var paymentTx = await _context.GetPaymentTransactionAsync(booking.Id, cancellationToken);

        // centralized mapping.
        return BookingMapper.ToDto(booking, BookingMapper.ToTransactionDto(paymentTx));
    }
}
