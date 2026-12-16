using FluentValidation;

namespace TutorHub.Application.Features.StudentWallets.CreateVnPayTopUp;

public class CreateVnPayTopUpCommandValidator : AbstractValidator<CreateVnPayTopUpCommand>
{
    public CreateVnPayTopUpCommandValidator()
    {
        RuleFor(x => x.Amount)
            .GreaterThanOrEqualTo(10_000m)
            .WithMessage("Top-up amount must be at least 10,000 VND.")
            .PrecisionScale(12, 0, ignoreTrailingZeros: true)
            .WithMessage("Số tiền nạp VND phải là số nguyên hợp lệ.");
    }
}
