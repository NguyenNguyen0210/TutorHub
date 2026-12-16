using FluentAssertions;
using TutorHub.Application.Features.Enrollments.AdminCancelEnrollment;
using TutorHub.Application.Features.Enrollments.CancelEnrollment;
using TutorHub.Application.Features.Enrollments.TutorCannotContinue;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Enrollments.CancelEnrollment;

public class CancelEnrollmentCommandValidatorTests
{
    private readonly CancelEnrollmentCommandValidator _studentValidator = new();
    private readonly TutorCannotContinueCommandValidator _tutorValidator = new();
    private readonly AdminCancelEnrollmentCommandValidator _adminValidator = new();

    [Fact]
    public void Validate_WhenValidCommand_Passes()
    {
        var command = new CancelEnrollmentCommand(Guid.NewGuid(), "Valid cancellation reason.");
        var result = _studentValidator.Validate(command);
        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validate_WhenEnrollmentIdEmpty_Fails()
    {
        var command = new CancelEnrollmentCommand(Guid.Empty, "Valid cancellation reason.");
        var result = _studentValidator.Validate(command);
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == "EnrollmentId");
    }

    [Theory]
    [InlineData("")]
    [InlineData("    ")]
    [InlineData("abcd")]
    [InlineData("  abcd  ")]
    public void Validate_WhenTrimmedReasonTooShort_FailsAcrossAllThreeEnrollmentValidators(string reason)
    {
        var id = Guid.NewGuid();
        _studentValidator.Validate(new CancelEnrollmentCommand(id, reason)).IsValid.Should().BeFalse();
        _tutorValidator.Validate(new TutorCannotContinueCommand(id, reason)).IsValid.Should().BeFalse();
        _adminValidator.Validate(new AdminCancelEnrollmentCommand(id, reason)).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("abcde")]
    [InlineData("   abcde   ")]
    public void Validate_WhenTrimmedReasonAtLowerBoundary_PassesAcrossAllThreeEnrollmentValidators(string reason)
    {
        var id = Guid.NewGuid();
        _studentValidator.Validate(new CancelEnrollmentCommand(id, reason)).IsValid.Should().BeTrue();
        _tutorValidator.Validate(new TutorCannotContinueCommand(id, reason)).IsValid.Should().BeTrue();
        _adminValidator.Validate(new AdminCancelEnrollmentCommand(id, reason)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validate_WhenTrimmedReasonAt500Chars_PassesAcrossAllThreeEnrollmentValidators()
    {
        var id = Guid.NewGuid();
        var exact500 = "  " + new string('a', 500) + "  ";
        _studentValidator.Validate(new CancelEnrollmentCommand(id, exact500)).IsValid.Should().BeTrue();
        _tutorValidator.Validate(new TutorCannotContinueCommand(id, exact500)).IsValid.Should().BeTrue();
        _adminValidator.Validate(new AdminCancelEnrollmentCommand(id, exact500)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validate_WhenTrimmedReasonExceeds500Chars_FailsAcrossAllThreeEnrollmentValidators()
    {
        var id = Guid.NewGuid();
        var longReason = new string('a', 501);
        _studentValidator.Validate(new CancelEnrollmentCommand(id, longReason)).IsValid.Should().BeFalse();
        _tutorValidator.Validate(new TutorCannotContinueCommand(id, longReason)).IsValid.Should().BeFalse();
        _adminValidator.Validate(new AdminCancelEnrollmentCommand(id, longReason)).IsValid.Should().BeFalse();
    }
}
