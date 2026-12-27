using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.Services;

namespace TutorHub.Application.Features.Disputes.AdminGetDisputeInvestigation;

public class AdminPreviewDisputeQueryValidator : AbstractValidator<AdminPreviewDisputeQuery>
{
    public AdminPreviewDisputeQueryValidator()
    {
        RuleFor(x => x.DisputeId).NotEmpty();
        RuleFor(x => x.Decision).IsInEnum().WithMessage("Unsupported dispute resolution decision.");

        When(x => x.Decision == DisputeResolutionDecision.StudentWinsPartialRefund, () =>
        {
            RuleFor(x => x.CustomRefundAmount)
                .NotNull().WithMessage("Custom refund amount is required for partial refund.")
                .GreaterThan(0m).WithMessage("Custom refund amount must be greater than 0.")
                .PrecisionScale(12, 2, ignoreTrailingZeros: true)
                .WithMessage("Custom refund amount cannot have more than 2 decimal places.");
        });
    }
}
