using MediatR;
using Microsoft.EntityFrameworkCore;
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
using TutorHub.Application.Features.Tutors.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.TutorApplications.GetMyTutorApplication;

public class GetMyTutorApplicationQueryHandler
    : IRequestHandler<GetMyTutorApplicationQuery, TutorApplicationDto?>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetMyTutorApplicationQueryHandler(IAppDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<TutorApplicationDto?> Handle(
        GetMyTutorApplicationQuery request,
        CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var application = await _context.TutorApplications
            .AsNoTracking()
            .Where(a => a.UserId == userId)
            .OrderBy(a =>
                a.Status == TutorApplicationStatus.Approved ? 0 :
                a.Status == TutorApplicationStatus.Pending ? 1 : 2)
            .ThenByDescending(a => a.SubmittedAt)
            .FirstOrDefaultAsync(cancellationToken);

        return application == null ? null : TutorApplicationDto.From(application);
    }
}
