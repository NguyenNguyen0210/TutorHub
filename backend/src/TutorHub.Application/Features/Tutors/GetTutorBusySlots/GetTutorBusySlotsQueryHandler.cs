using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Tutors.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Tutors.GetTutorBusySlots;

public class GetTutorBusySlotsQueryHandler : IRequestHandler<GetTutorBusySlotsQuery, IReadOnlyList<TutorBusySlotDto>>
{
    private const int DefaultRangeDays = 14;
    private const int MaxRangeDays = 30;

    private readonly IAppDbContext _context;
    private readonly IClock _clock;

    public GetTutorBusySlotsQueryHandler(IAppDbContext context, IClock clock)
    {
        _context = context;
        _clock = clock;
    }

    public async Task<IReadOnlyList<TutorBusySlotDto>> Handle(GetTutorBusySlotsQuery request, CancellationToken cancellationToken)
    {
        if (request.From.HasValue && request.From.Value.Kind != DateTimeKind.Utc)
        {
            throw new BadRequestException("From must be in UTC format (ISO 8601 with Z).");
        }

        if (request.To.HasValue && request.To.Value.Kind != DateTimeKind.Utc)
        {
            throw new BadRequestException("To must be in UTC format (ISO 8601 with Z).");
        }

        var isPublicTutor = await _context.TutorProfiles
            .AsNoTracking()
            .AnyAsync(tp => tp.Id == request.TutorProfileId
                && tp.User.Status == AccountStatus.Active
                && _context.TutorApplications.Any(a =>
                    a.UserId == tp.UserId && a.Status == TutorApplicationStatus.Approved),
                cancellationToken);

        if (!isPublicTutor)
        {
            throw new NotFoundException("TutorProfile", request.TutorProfileId);
        }

        var now = _clock.UtcNow;
        var from = request.From ?? now;

        if (from < now.AddDays(-1))
        {
            from = now.AddDays(-1);
        }

        var maxAllowedTo = from.AddDays(MaxRangeDays);
        var to = request.To ?? from.AddDays(DefaultRangeDays);

        if (to <= from)
        {
            to = from.AddDays(DefaultRangeDays);
        }
        else if (to > maxAllowedTo)
        {
            to = maxAllowedTo;
        }

        var busySlots = await _context.Sessions
            .AsNoTracking()
            .Where(s => s.Enrollment.TutorProfileId == request.TutorProfileId &&
                        s.Status == SessionStatus.Scheduled &&
                        s.StartAt.HasValue &&
                        s.EndAt.HasValue &&
                        s.EndAt.Value > from &&
                        s.StartAt.Value < to)
            .OrderBy(s => s.StartAt)
            .Select(s => new TutorBusySlotDto
            {
                StartAt = s.StartAt!.Value,
                EndAt = s.EndAt!.Value
            })
            .ToListAsync(cancellationToken);

        return busySlots;
    }
}
