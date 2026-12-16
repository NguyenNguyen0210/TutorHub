using FluentAssertions;
using TutorHub.Application.Features.StudentWallets.AdminAdjustWallet;
using TutorHub.Application.Features.StudentWallets.AdminRejectTopUp;
using TutorHub.Application.Features.StudentWallets.CreateVnPayTopUp;
using TutorHub.Application.Features.Wallets.CreateWithdrawal;
using TutorHub.Application.Features.Wallets.FailWithdrawal;
using TutorHub.Domain.Enums;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.StudentWallets;

public class StudentWalletValidatorTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1000)]
    [InlineData(9999)]
    [InlineData(10000.5)]
    public void CreateVnPayTopUpValidator_Fails_WhenAmountIsInvalidOrNonInteger(decimal amount)
    {
        var validator = new CreateVnPayTopUpCommandValidator();
        var result = validator.Validate(new CreateVnPayTopUpCommand(amount));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == "Amount");
    }

    [Fact]
    public void CreateVnPayTopUpValidator_Passes_WhenAmountIs10000OrMore()
    {
        var validator = new CreateVnPayTopUpCommandValidator();
        var result = validator.Validate(new CreateVnPayTopUpCommand(10_000m));

        result.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AdminRejectTopUpValidator_Fails_WhenReasonEmpty(string reason)
    {
        var validator = new AdminRejectTopUpCommandValidator();
        var result = validator.Validate(new AdminRejectTopUpCommand(Guid.NewGuid(), reason));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == "Reason");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void FailWithdrawalValidator_Fails_WhenReasonEmpty(string reason)
    {
        var validator = new FailWithdrawalCommandValidator();
        var result = validator.Validate(new FailWithdrawalCommand(Guid.NewGuid(), reason));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == "Reason");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5000)]
    [InlineData(50000.25)]
    public void AdminAdjustStudentWalletValidator_Fails_WhenAmountIsInvalidOrFractional(decimal amount)
    {
        var validator = new AdminAdjustStudentWalletCommandValidator();
        var command = new AdminAdjustStudentWalletCommand(
            StudentWalletId: Guid.NewGuid(),
            Amount: amount,
            Direction: FinancialDirection.Credit,
            Reason: "Valid reconciliation reason"
        );
        var result = validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == "Amount");
    }

    [Fact]
    public void CreateWithdrawalValidator_RejectsMoreThanTwoDecimalPlaces()
    {
        var validator = new CreateWithdrawalCommandValidator();
        var result = validator.Validate(new CreateWithdrawalCommand(50_000.123m));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == "Amount");
    }

    [Fact]
    public void AdminAdjustStudentWalletValidator_Fails_WhenReasonEmpty()
    {
        var validator = new AdminAdjustStudentWalletCommandValidator();
        var command = new AdminAdjustStudentWalletCommand(
            StudentWalletId: Guid.NewGuid(),
            Amount: 50_000m,
            Direction: FinancialDirection.Credit,
            Reason: ""
        );
        var result = validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == "Reason");
    }
}
