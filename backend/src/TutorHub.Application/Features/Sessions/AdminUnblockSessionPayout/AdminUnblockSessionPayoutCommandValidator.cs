using FluentValidation;

namespace TutorHub.Application.Features.Sessions.AdminUnblockSessionPayout;

public class AdminUnblockSessionPayoutCommandValidator : AbstractValidator<AdminUnblockSessionPayoutCommand>
{
    public AdminUnblockSessionPayoutCommandValidator()
    {
        RuleFor(x => x.SessionId)
            .NotEmpty().WithMessage("SessionId is required.");

        RuleFor(x => x.Reason)
            .NotEmpty().WithMessage("Reconciliation reason is required.")
            .Must(r => !string.IsNullOrWhiteSpace(r) && r.Trim().Length >= 5)
            .WithMessage("Reconciliation reason must be at least 5 characters.")
            .Must(r => r is null || r.Trim().Length <= 500)
            .WithMessage("Reconciliation reason cannot exceed 500 characters.");
    }
}
