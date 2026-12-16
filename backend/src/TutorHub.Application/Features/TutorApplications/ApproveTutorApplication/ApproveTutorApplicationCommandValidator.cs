using FluentValidation;

namespace TutorHub.Application.Features.TutorApplications.ApproveTutorApplication;

public class ApproveTutorApplicationCommandValidator : AbstractValidator<ApproveTutorApplicationCommand>
{
    public ApproveTutorApplicationCommandValidator()
    {
        RuleFor(x => x.ApplicationId).NotEmpty();
    }
}
