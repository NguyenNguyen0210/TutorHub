using FluentAssertions;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using Xunit;

namespace TutorHub.Domain.UnitTests.Entities;

public class TopUpRequestTests
{
    private static TopUpRequest CreatePendingRequest(decimal amount = 100_000m, string reference = "TUTORHUB NAP A1B2C3D4 7F92") => new()
    {
        Id = Guid.NewGuid(),
        StudentWalletId = Guid.NewGuid(),
        Amount = amount,
        TransferReference = reference,
        RequestedAt = DateTime.UtcNow
    };

    [Fact]
    public void Confirm_WhenPending_TransitionsToConfirmed()
    {
        var request = CreatePendingRequest();
        var adminId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        request.Confirm(adminId, now, "Transfer verified");

        request.Status.Should().Be(TopUpRequestStatus.Confirmed);
        request.ProcessedByAdminId.Should().Be(adminId);
        request.ProcessedAt.Should().Be(now);
        request.AdminNote.Should().Be("Transfer verified");
    }

    [Fact]
    public void Confirm_WhenAlreadyConfirmed_ThrowsInvalidOperationException()
    {
        var request = CreatePendingRequest();
        var adminId = Guid.NewGuid();
        request.Confirm(adminId, DateTime.UtcNow);

        var act = () => request.Confirm(adminId, DateTime.UtcNow);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Cannot confirm top-up request in 'Confirmed' status*");
    }

    [Fact]
    public void Reject_WhenPending_TransitionsToRejected()
    {
        var request = CreatePendingRequest();
        var adminId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        request.Reject(adminId, "Invalid transaction code", now);

        request.Status.Should().Be(TopUpRequestStatus.Rejected);
        request.ProcessedByAdminId.Should().Be(adminId);
        request.ProcessedAt.Should().Be(now);
        request.RejectionReason.Should().Be("Invalid transaction code");
    }

    [Fact]
    public void Reject_WhenReasonEmpty_ThrowsArgumentException()
    {
        var request = CreatePendingRequest();
        var adminId = Guid.NewGuid();

        var act = () => request.Reject(adminId, "", DateTime.UtcNow);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Reject_WhenAlreadyRejected_ThrowsInvalidOperationException()
    {
        var request = CreatePendingRequest();
        var adminId = Guid.NewGuid();
        request.Reject(adminId, "Reason 1", DateTime.UtcNow);

        var act = () => request.Reject(adminId, "Reason 2", DateTime.UtcNow);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Cannot reject top-up request in 'Rejected' status*");
    }

    [Fact]
    public void VerifiedGatewaySuccess_AfterEarlierRejection_RecordsPayment()
    {
        var request = CreatePendingRequest(reference: "TOPUP202612140001");
        request.RejectViaGateway("Earlier failed callback", DateTime.UtcNow);

        var confirmedAt = new DateTime(2030, 7, 1, 12, 0, 0, DateTimeKind.Utc);
        request.ConfirmViaGateway("123456789", confirmedAt);

        request.Status.Should().Be(TopUpRequestStatus.Confirmed);
        request.RejectionReason.Should().BeNull();
        request.ProcessedAt.Should().Be(confirmedAt);
    }

    [Fact]
    public void ConfirmViaGateway_WhenManuallyRejectedByAdmin_ThrowsInvalidOperationException()
    {
        var request = CreatePendingRequest(reference: "TOPUP202612140002");
        request.Reject(Guid.NewGuid(), "Suspected fraud", DateTime.UtcNow);

        var act = () => request.ConfirmViaGateway("987654321", DateTime.UtcNow.AddMinutes(1));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*manually rejected by an administrator*");
        request.Status.Should().Be(TopUpRequestStatus.Rejected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ConfirmViaGateway_WhenTransactionNoEmpty_ThrowsArgumentException(string transactionNo)
    {
        var request = CreatePendingRequest(reference: "TOPUP202612140003");

        var act = () => request.ConfirmViaGateway(transactionNo, DateTime.UtcNow);

        act.Should().Throw<ArgumentException>()
            .WithMessage("*transaction number*");
    }

    [Theory]
    [InlineData("TOPUP20261214ABC", true)]
    [InlineData("topup_123", true)]
    [InlineData("TUTORHUB NAP 123", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsGatewayReference_DetectsGatewayPrefixOnly(string? reference, bool expected)
    {
        TopUpRequest.IsGatewayReference(reference).Should().Be(expected);
    }
}
