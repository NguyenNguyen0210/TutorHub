using FluentAssertions;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using Xunit;

namespace TutorHub.Domain.UnitTests.Entities;

public class WithdrawalTests
{
    private static Withdrawal CreateWithdrawal(WithdrawalStatus status = WithdrawalStatus.Pending)
    {
        var now = new DateTime(2030, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var adminId = Guid.NewGuid();
        var withdrawal = new Withdrawal { Id = Guid.NewGuid() };

        switch (status)
        {
            case WithdrawalStatus.Pending:
                break;
            case WithdrawalStatus.Processing:
                withdrawal.MarkProcessing(adminId, now);
                break;
            case WithdrawalStatus.Completed:
                withdrawal.MarkProcessing(adminId, now);
                withdrawal.Complete(adminId, now.AddMinutes(5));
                break;
            case WithdrawalStatus.Failed:
                withdrawal.MarkProcessing(adminId, now);
                withdrawal.Fail("Initial test failure", adminId, now.AddMinutes(5));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(status), status, null);
        }

        return withdrawal;
    }

    [Fact]
    public void MarkProcessing_FromPending_TransitionsToProcessingAndSetsAudit()
    {
        // Arrange
        var withdrawal = CreateWithdrawal(WithdrawalStatus.Pending);
        var adminId = Guid.NewGuid();
        var now = new DateTime(2030, 6, 15, 14, 0, 0, DateTimeKind.Utc);

        // Act
        withdrawal.MarkProcessing(adminId, now);

        // Assert
        withdrawal.Status.Should().Be(WithdrawalStatus.Processing);
        withdrawal.ProcessingStartedByAdminId.Should().Be(adminId);
        withdrawal.ProcessingStartedAt.Should().Be(now);
    }

    [Theory]
    [InlineData(WithdrawalStatus.Processing)]
    [InlineData(WithdrawalStatus.Completed)]
    [InlineData(WithdrawalStatus.Failed)]
    public void MarkProcessing_FromNonPending_ThrowsInvalidOperationException(WithdrawalStatus status)
    {
        // Arrange
        var withdrawal = CreateWithdrawal(status);

        // Act
        var act = () => withdrawal.MarkProcessing(Guid.NewGuid(), DateTime.UtcNow);

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Must be in Pending status*");
    }

    [Fact]
    public void Complete_FromProcessing_TransitionsToCompletedAndSetsAudit()
    {
        // Arrange
        var withdrawal = CreateWithdrawal(WithdrawalStatus.Processing);
        var adminId = Guid.NewGuid();
        var completedAt = new DateTime(2030, 6, 15, 16, 30, 0, DateTimeKind.Utc);

        // Act
        withdrawal.Complete(adminId, completedAt);

        // Assert
        withdrawal.Status.Should().Be(WithdrawalStatus.Completed);
        withdrawal.ProcessedByAdminId.Should().Be(adminId);
        withdrawal.ProcessedAt.Should().Be(completedAt);
    }

    [Fact]
    public void Complete_FromPending_ThrowsInvalidOperationException()
    {
        // Arrange (Strict State Machine Guard)
        var withdrawal = CreateWithdrawal(WithdrawalStatus.Pending);

        // Act
        var act = () => withdrawal.Complete(Guid.NewGuid(), DateTime.UtcNow);

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Must be in Processing status*");
    }

    [Theory]
    [InlineData(WithdrawalStatus.Completed)]
    [InlineData(WithdrawalStatus.Failed)]
    public void Complete_FromTerminalStatus_ThrowsInvalidOperationException(WithdrawalStatus status)
    {
        // Arrange (Idempotency Guard)
        var withdrawal = CreateWithdrawal(status);

        // Act
        var act = () => withdrawal.Complete(Guid.NewGuid(), DateTime.UtcNow);

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Must be in Processing status*");
    }

    [Fact]
    public void Fail_FromProcessing_TransitionsToFailedAndRecordsReason()
    {
        // Arrange
        var withdrawal = CreateWithdrawal(WithdrawalStatus.Processing);
        var adminId = Guid.NewGuid();
        var reason = "Invalid bank account number";
        var failedAt = new DateTime(2030, 6, 15, 18, 45, 0, DateTimeKind.Utc);

        // Act
        withdrawal.Fail(reason, adminId, failedAt);

        // Assert
        withdrawal.Status.Should().Be(WithdrawalStatus.Failed);
        withdrawal.FailureReason.Should().Be(reason);
        withdrawal.ProcessedByAdminId.Should().Be(adminId);
        withdrawal.ProcessedAt.Should().Be(failedAt);
    }

    [Fact]
    public void Fail_FromPending_ThrowsInvalidOperationException()
    {
        // Arrange (Strict State Machine Guard)
        var withdrawal = CreateWithdrawal(WithdrawalStatus.Pending);

        // Act
        var act = () => withdrawal.Fail("Reason", Guid.NewGuid(), DateTime.UtcNow);

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Must be in Processing status*");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Fail_WithoutReason_ThrowsArgumentException(string? invalidReason)
    {
        // Arrange
        var withdrawal = CreateWithdrawal(WithdrawalStatus.Processing);

        // Act
        var act = () => withdrawal.Fail(invalidReason!, Guid.NewGuid(), DateTime.UtcNow);

        // Assert
        act.Should().Throw<ArgumentException>()
            .WithMessage("*Failure reason is mandatory*");
    }

    [Theory]
    [InlineData(WithdrawalStatus.Completed)]
    [InlineData(WithdrawalStatus.Failed)]
    public void Fail_FromTerminalStatus_ThrowsInvalidOperationException(WithdrawalStatus status)
    {
        // Arrange (Idempotency Guard)
        var withdrawal = CreateWithdrawal(status);

        // Act
        var act = () => withdrawal.Fail("Some reason", Guid.NewGuid(), DateTime.UtcNow);

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Must be in Processing status*");
    }
}
