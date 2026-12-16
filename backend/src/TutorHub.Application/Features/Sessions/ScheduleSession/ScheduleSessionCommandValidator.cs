using FluentValidation;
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

namespace TutorHub.Application.Features.Sessions.ScheduleSession;

public class ScheduleSessionCommandValidator : AbstractValidator<ScheduleSessionCommand>
{
    public ScheduleSessionCommandValidator(IClock clock)
    {
        RuleFor(x => x.SessionId)
            .NotEmpty().WithMessage("SessionId is required.");

        RuleFor(x => x.StartAt)
            .NotEmpty().WithMessage("StartAt is required.")
            .Must(startAt => startAt.Kind == DateTimeKind.Utc)
            .WithMessage("StartAt must be in UTC format (ISO 8601 with Z).")
            .Must(startAt => startAt > clock.UtcNow)
            .WithMessage("Session start time must be in the future.");

        RuleFor(x => x.EndAt)
            .NotEmpty().WithMessage("EndAt is required.")
            .Must(endAt => endAt.Kind == DateTimeKind.Utc)
            .WithMessage("EndAt must be in UTC format (ISO 8601 with Z).")
            .Must((cmd, endAt) => endAt > cmd.StartAt)
            .WithMessage("Session end time must be greater than start time.");
    }
}
