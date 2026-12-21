using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Tutors.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.TutorApplications.ResubmitTutorApplication;

public class ResubmitTutorApplicationCommandHandler
    : IRequestHandler<ResubmitTutorApplicationCommand, TutorApplicationDto>
{
    private readonly NotificationService _notifications;
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly ICurrentUserService _currentUserService;

    public ResubmitTutorApplicationCommandHandler(
        NotificationService notifications,
        IAppDbContext context, IClock clock, ICurrentUserService currentUserService)
    {
        _notifications = notifications;
        _context = context;
        _clock = clock;
        _currentUserService = currentUserService;
    }

    public async Task<TutorApplicationDto> Handle(
        ResubmitTutorApplicationCommand request,
        CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var user = await _context.Users
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

        if (user == null)
            throw new NotFoundException("User", userId);

        if (user.Role != UserRole.Tutor)
            throw new BadRequestException(
                "Only users with the Tutor role can resubmit a Tutor application.");

        // only a Rejected latest application may start a new Pending cycle.
        var latest = await _context.TutorApplications
            .Where(a => a.UserId == userId)
            .OrderByDescending(a => a.SubmittedAt)
            .ThenByDescending(a => a.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (latest == null)
            throw new BadRequestException(
                "You have no previous application. Use the initial submit endpoint instead.");

        if (latest.Status == TutorApplicationStatus.Pending)
            throw new ConflictException(
                "You already have a pending application under review.");

        if (latest.Status == TutorApplicationStatus.Approved)
            throw new ConflictException(
                "Your Tutor application has already been approved. You cannot resubmit.");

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
        var messages = await _notifications.CreateAsync(new TutorApplicationSubmittedNotice(application.Id, application.UserId), cancellationToken);

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
            await _notifications.SendAsync(messages, cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.TutorApplicationsActivePerUserIndex))
        {
            throw new ConflictException(
                "You already have an active (pending or approved) tutor application.");
        }

        return TutorApplicationDto.From(application);
    }
}
