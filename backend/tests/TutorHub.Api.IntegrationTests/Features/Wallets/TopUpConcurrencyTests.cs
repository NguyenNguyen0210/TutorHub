using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Payments.GetPaymentResult;
using TutorHub.Application.Features.Payments.HandlePaymentWebhook;
using TutorHub.Application.Features.StudentWallets.AdminConfirmTopUp;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Payments.VnPay;

namespace TutorHub.Api.IntegrationTests;

public class TopUpConcurrencyTests : IntegrationTestBase
{
    public TopUpConcurrencyTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task RepeatedConfirmations_OnlyCreditWalletOnce()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var wallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = studentUser.Id,
            StudentProfileId = student.Id,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        var topUp = new TopUpRequest
        {
            Id = Guid.NewGuid(),
            WalletId = wallet.Id,
            Amount = 150_000m,
            TransferReference = $"TEST-{Guid.NewGuid():N}",
            RequestedAt = DateTime.UtcNow
        };
        Db.Wallets.Add(wallet);
        Db.TopUpRequests.Add(topUp);
        await Db.SaveChangesAsync();
        SetCurrentUser(admin.Id, UserRole.Admin);

        var command = new AdminConfirmTopUpCommand(topUp.Id, "Matched legacy bank settlement receipt");
        await SendAsync(command);
        await SendAsync(command);

        var balance = await Db.Wallets.AsNoTracking().Where(w => w.Id == wallet.Id)
            .Select(w => w.AvailableBalance).SingleAsync();
        balance.Should().Be(150_000m);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(t =>
            t.ReferenceId == topUp.Id && t.Type == WalletTransactionType.TopUpCredit)).Should().Be(1);
        (await Db.AuditLogs.AsNoTracking().CountAsync(a =>
            a.EntityId == topUp.Id.ToString() && a.Action == "TOPUP_CONFIRMED")).Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepeatedGatewayCallbacks_OnlyCreditWalletOnce(bool earlierFailure)
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var wallet = new Wallet
        {
            Id = Guid.NewGuid(), UserId = studentUser.Id, StudentProfileId = student.Id,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };
        var topUp = new TopUpRequest
        {
            Id = Guid.NewGuid(), WalletId = wallet.Id, Amount = 150_000m,
            TransferReference = $"TOPUP{Guid.NewGuid():N}", RequestedAt = DateTime.UtcNow
        };
        if (earlierFailure)
        {
            topUp.RejectViaGateway("Previous failed gateway attempt", DateTime.UtcNow);
        }
        Db.Wallets.Add(wallet);
        Db.TopUpRequests.Add(topUp);
        await Db.SaveChangesAsync();

        using var firstScope = Factory.Services.CreateScope();
        using var secondScope = Factory.Services.CreateScope();
        var parameters = new Dictionary<string, string> { ["reference"] = topUp.TransferReference };

        Task<PaymentWebhookAck> InvokeAsync(IServiceProvider services)
        {
            var handler = new HandlePaymentWebhookCommandHandler(
                new RecordingEmailSender().CreateService(services.GetRequiredService<IAppDbContext>()),
                services.GetRequiredService<IAppDbContext>(),
                StubIntegrationClock.Instance,
                new ValidTopUpGateway(),
                services.GetRequiredService<IEnrollmentActivationService>(),
                services.GetRequiredService<IAuditLogService>(),
                NullLogger<HandlePaymentWebhookCommandHandler>.Instance);
            return handler.Handle(new HandlePaymentWebhookCommand(parameters), CancellationToken.None);
        }

        var firstReply = await InvokeAsync(firstScope.ServiceProvider);
        var secondReply = await InvokeAsync(secondScope.ServiceProvider);
        new[] { firstReply.Code, secondReply.Code }.Should().Equal(["00", "02"]);
        (await Db.TopUpRequests.AsNoTracking().SingleAsync(t => t.Id == topUp.Id)).Status
            .Should().Be(TopUpRequestStatus.Confirmed);
        (await Db.Wallets.AsNoTracking().Where(w => w.Id == wallet.Id)
            .Select(w => w.AvailableBalance).SingleAsync()).Should().Be(150_000m);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(t =>
            t.ReferenceId == topUp.Id && t.Type == WalletTransactionType.TopUpCredit)).Should().Be(1);
    }

    [Fact]
    public async Task VnPayCallback_IncompletePayloadDoesNotReject_AndGatewayFailThenSuccessCreditsOnce()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var wallet = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = studentUser.Id,
            StudentProfileId = student.Id,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        var topUp = new TopUpRequest
        {
            Id = Guid.NewGuid(),
            WalletId = wallet.Id,
            Amount = 150_000m,
            TransferReference = $"TOPUP{Guid.NewGuid():N}"[..20],
            RequestedAt = DateTime.UtcNow
        };
        Db.Wallets.Add(wallet);
        Db.TopUpRequests.Add(topUp);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var vnPayOptions = Scope.ServiceProvider.GetRequiredService<IOptions<VnPayOptions>>().Value;

        Dictionary<string, string> SignParams(Dictionary<string, string> raw)
        {
            var lib = new VnPayLibrary();
            foreach (var (k, v) in raw) lib.AddResponseData(k, v);
            var signed = new Dictionary<string, string>(raw)
            {
                ["vnp_SecureHash"] = lib.CreateResponseSignature(vnPayOptions.HashSecret)
            };
            return signed;
        }

        // 1. Incomplete callback (missing vnp_TransactionStatus & vnp_TransactionNo) -> RspCode "99", TopUp stays Pending!
        var incomplete = SignParams(new Dictionary<string, string>
        {
            ["vnp_TmnCode"] = vnPayOptions.TmnCode,
            ["vnp_Amount"] = VnPayLibrary.FormatMinorUnits(150_000m),
            ["vnp_CurrCode"] = "VND",
            ["vnp_TxnRef"] = topUp.TransferReference,
            ["vnp_ResponseCode"] = "00"
        });
        var incompleteAck = await SendAsync(new HandlePaymentWebhookCommand(incomplete));
        incompleteAck.Code.Should().Be("99");
        (await Db.TopUpRequests.AsNoTracking().SingleAsync(t => t.Id == topUp.Id)).Status.Should().Be(TopUpRequestStatus.Pending);

        // 2. Valid gateway failure (24/02) -> TopUp Rejected, balance remains 0
        var failed = SignParams(new Dictionary<string, string>
        {
            ["vnp_TmnCode"] = vnPayOptions.TmnCode,
            ["vnp_Amount"] = VnPayLibrary.FormatMinorUnits(150_000m),
            ["vnp_CurrCode"] = "VND",
            ["vnp_TxnRef"] = topUp.TransferReference,
            ["vnp_ResponseCode"] = "24",
            ["vnp_TransactionStatus"] = "02",
            ["vnp_TransactionNo"] = "990001"
        });
        var failedAck = await SendAsync(new HandlePaymentWebhookCommand(failed));
        failedAck.Code.Should().Be("00");
        (await Db.TopUpRequests.AsNoTracking().SingleAsync(t => t.Id == topUp.Id)).Status.Should().Be(TopUpRequestStatus.Rejected);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == wallet.Id)).AvailableBalance.Should().Be(0m);

        // 3. Subsequent valid gateway success (00/00) -> Gateway Recovery confirms & credits wallet ONCE
        var succeeded = SignParams(new Dictionary<string, string>
        {
            ["vnp_TmnCode"] = vnPayOptions.TmnCode,
            ["vnp_Amount"] = VnPayLibrary.FormatMinorUnits(150_000m),
            ["vnp_CurrCode"] = "VND",
            ["vnp_TxnRef"] = topUp.TransferReference,
            ["vnp_ResponseCode"] = "00",
            ["vnp_TransactionStatus"] = "00",
            ["vnp_TransactionNo"] = "990002"
        });
        var successAck = await SendAsync(new HandlePaymentWebhookCommand(succeeded));
        successAck.Code.Should().Be("00");

        // 4. Duplicate IPN -> returns "02", no second credit
        var dupAck = await SendAsync(new HandlePaymentWebhookCommand(succeeded));
        dupAck.Code.Should().Be("02");

        (await Db.TopUpRequests.AsNoTracking().SingleAsync(t => t.Id == topUp.Id)).Status.Should().Be(TopUpRequestStatus.Confirmed);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == wallet.Id)).AvailableBalance.Should().Be(150_000m);
        (await Db.WalletTransactions.AsNoTracking().CountAsync(t =>
            t.ReferenceId == topUp.Id && t.Type == WalletTransactionType.TopUpCredit)).Should().Be(1);
    }

    [Fact]
    public void TopUpRequest_IsGatewayTopUp_DependsOnlyOnTransferReferencePrefix_NotAdminNote()
    {
        var manualWithVnPayInNote = new TopUpRequest
        {
            Id = Guid.NewGuid(),
            TransferReference = "LEGACY-BANK-001",
            AdminNote = "Student wrote VNPay in bank transfer memo"
        };
        var gatewayTopUp = new TopUpRequest
        {
            Id = Guid.NewGuid(),
            TransferReference = "TOPUP261215ABCDEF",
            AdminNote = null
        };

        manualWithVnPayInNote.IsGatewayTopUp.Should().BeFalse();
        gatewayTopUp.IsGatewayTopUp.Should().BeTrue();
    }

    private sealed class ValidTopUpGateway : IPaymentGateway
    {
        public string CreateRedirect(PaymentRedirectRequest request) => "https://payment.test";

        public PaymentCallbackResult VerifyAndParseCallback(IReadOnlyDictionary<string, string> parameters)
            => new(true, null, parameters["reference"], 150_000m, true, "123456789", "00");

        public PaymentWebhookAck BuildAcknowledgement(PaymentWebhookOutcome outcome)
            => new(outcome switch
            {
                PaymentWebhookOutcome.Success => "00",
                PaymentWebhookOutcome.Duplicate => "02",
                _ => "99"
            }, outcome.ToString());
    }
}

public class TopUpReturnStatusTests : IntegrationTestBase
{
    public TopUpReturnStatusTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task SignedSuccessfulReturn_IsPendingUntilWalletCreditCommits()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (user, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var wallet = new Wallet
        {
            Id = Guid.NewGuid(), UserId = user.Id, StudentProfileId = student.Id,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };
        var topUp = new TopUpRequest
        {
            Id = Guid.NewGuid(), Wallet = wallet, WalletId = wallet.Id,
            Amount = 100_000m, TransferReference = $"TOPUP{Guid.NewGuid():N}",
            RequestedAt = DateTime.UtcNow
        };
        Db.Wallets.Add(wallet);
        Db.TopUpRequests.Add(topUp);
        await Db.SaveChangesAsync();

        var gateway = new Mock<IPaymentGateway>();
        gateway.Setup(g => g.VerifyAndParseCallback(It.IsAny<IReadOnlyDictionary<string, string>>()))
            .Returns(new PaymentCallbackResult(true, null, topUp.TransferReference,
                topUp.Amount, true, "12345"));
        var handler = new GetPaymentResultQueryHandler(Db, gateway.Object);
        var query = new GetPaymentResultQuery(new Dictionary<string, string>());

        var pending = await handler.Handle(query, CancellationToken.None);
        pending.Success.Should().BeFalse();

        wallet.CreditAvailable(topUp.Amount, DateTime.UtcNow);
        topUp.ConfirmViaGateway("12345", DateTime.UtcNow);
        await Db.SaveChangesAsync();
        var confirmed = await handler.Handle(query, CancellationToken.None);
        confirmed.Success.Should().BeTrue();
    }
}
