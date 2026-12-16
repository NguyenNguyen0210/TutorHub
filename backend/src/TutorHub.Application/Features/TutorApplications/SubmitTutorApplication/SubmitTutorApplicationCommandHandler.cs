using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Events;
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
using TutorHub.Application.Features.Tutors.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.TutorApplications.SubmitTutorApplication;

public class SubmitTutorApplicationCommandHandler
    : IRequestHandler<SubmitTutorApplicationCommand, TutorApplicationDto>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly ICurrentUserService _currentUserService;

    public SubmitTutorApplicationCommandHandler(IAppDbContext context, IClock clock, ICurrentUserService currentUserService)
    {
        _context = context;
        _clock = clock;
        _currentUserService = currentUserService;
    }

    public async Task<TutorApplicationDto> Handle(
        SubmitTutorApplicationCommand request,
        CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var user = await _context.Users
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

        if (user == null)
            throw new NotFoundException("User", userId);

        if (user.Role != UserRole.Tutor)
            throw new BadRequestException(
                "Only users with the Tutor role can submit a Tutor application.");

        // Guard: at most one Pending application
        var hasPending = await _context.TutorApplications
            .AnyAsync(a => a.UserId == userId
                && a.Status == TutorApplicationStatus.Pending,
                cancellationToken);

        if (hasPending)
            throw new ConflictException(
                "You already have a pending application under review. " +
                "Please wait for Admin to complete the review.");

        // Guard: already approved
        var hasApproved = await _context.TutorApplications
            .AnyAsync(a => a.UserId == userId
                && a.Status == TutorApplicationStatus.Approved,
                cancellationToken);

        if (hasApproved)
            throw new ConflictException(
                "Your Tutor application has already been approved. " +
                "You cannot submit another application.");

        var application = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Bio = request.Bio.Trim(),
            Education = request.Education.Trim(),
            University = request.University?.Trim() ?? request.Education.Trim(),
            Major = request.Major?.Trim(),
            DegreeLevel = request.DegreeLevel?.Trim(),
            Certifications = request.Certifications?.Trim(),
            Subject = request.Subject?.Trim(),
            SubjectSub = request.SubjectSub?.Trim(),
            ExperienceYears = request.ExperienceYears,
            Methodology = request.Methodology?.Trim(),
            Achievements = request.Achievements?.Trim(),
            DocumentsJson = await ApplicationDocuments.ResolveAsync(_context, userId,
                request.DocumentIds, request.DocumentsJson, cancellationToken),
            SubmittedAt = _clock.UtcNow
        };

        _context.TutorApplications.Add(application);

        // Enqueue Outbox Message in same SaveChangesAsync transaction;
        // UX_TutorApplications_OneActivePerUser enforces at most one Pending/Approved application per user.
        _context.AddOutboxMessage(new TutorApplicationSubmittedEvent(application.Id, application.UserId));

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.TutorApplicationsActivePerUserIndex))
        {
            throw new ConflictException(
                "You already have an active (pending or approved) tutor application.");
        }

        return TutorApplicationDto.From(application);
    }
}
