using FluentValidation;

namespace TutorHub.Application.Features.Sessions.ScheduleSessionsBatch;

public class ScheduleSessionsBatchValidator : AbstractValidator<ScheduleSessionsBatchCommand>
{
    public ScheduleSessionsBatchValidator()
    {
        RuleFor(x => x.Items)
            .NotEmpty().WithMessage("Items is required.")
            .Must(items => items is null || items.Count <= 50).WithMessage("Items must not exceed 50.");

        RuleForEach(x => x.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.SessionId)
                .NotEmpty().WithMessage("SessionId is required.");

            item.RuleFor(i => i.StartAt)
                .NotEmpty().WithMessage("StartAt is required.")
                .Must(startAt => startAt.Kind == DateTimeKind.Utc)
                .WithMessage("StartAt must be in UTC format (ISO 8601 with Z).");

            item.RuleFor(i => i.EndAt)
                .NotEmpty().WithMessage("EndAt is required.")
                .Must(endAt => endAt.Kind == DateTimeKind.Utc)
                .WithMessage("EndAt must be in UTC format (ISO 8601 with Z).")
                .Must((entry, endAt) => endAt > entry.StartAt)
                .WithMessage("Session end time must be greater than start time.");
        });

        RuleFor(x => x.Items)
            .Must(items => items.Select(i => i.SessionId).Distinct().Count() == items.Count)
            .WithMessage("SessionIds must be distinct.")
            .When(x => x.Items is { Count: > 0 });
    }
}
