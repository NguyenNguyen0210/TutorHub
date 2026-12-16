using System.Net;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Infrastructure.Payments.VnPay;
using Xunit;

namespace TutorHub.Infrastructure.UnitTests.VnPay;

public class VnPayPaymentGatewayTests
{
    private const string Secret = "test-secret-key-0123456789abcdef";
    private const string TmnCode = "TESTTMN";

    private static VnPayPaymentGateway CreateGateway() => new(
        Options.Create(new VnPayOptions
        {
            TmnCode = TmnCode,
            HashSecret = Secret,
            BaseUrl = "https://sandbox.test/paymentv2/vpcpay.html",
            ReturnUrl = "https://app.test/api/v1/payments/vnpay/return"
        }));

    private static Dictionary<string, string> SignIndependentVector(
        Dictionary<string, string> fields,
        string secret = Secret)
    {
        var ordered = fields
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{WebUtility.UrlEncode(kv.Key)}={WebUtility.UrlEncode(kv.Value)}");
        var raw = string.Join("&", ordered);
        var hash = Convert.ToHexString(
            HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(raw)))
            .ToLowerInvariant();

        var signed = new Dictionary<string, string>(fields, StringComparer.OrdinalIgnoreCase)
        {
            ["vnp_SecureHash"] = hash
        };
        return signed;
    }

    private static Dictionary<string, string> SignCallback(
        string txnRef, decimal majorAmount, string responseCode, string? status, string? txnNo,
        string? tmnOverride = null, string? amountOverride = null, string? secretOverride = null)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["vnp_TmnCode"] = tmnOverride ?? TmnCode,
            ["vnp_CurrCode"] = "VND",
            ["vnp_TxnRef"] = txnRef,
            ["vnp_ResponseCode"] = responseCode,
            ["vnp_Amount"] = amountOverride ?? VnPayLibrary.FormatMinorUnits(majorAmount)
        };
        if (status is not null) fields["vnp_TransactionStatus"] = status;
        if (txnNo is not null) fields["vnp_TransactionNo"] = txnNo;

        return SignIndependentVector(fields, secretOverride ?? Secret);
    }

    [Fact]
    public void CreateRedirect_MatchesIndependentHmacSha512VectorAndNormalizesIpv4MappedIpv6()
    {
        var createdAt = new DateTime(2026, 12, 15, 3, 0, 0, DateTimeKind.Utc);
        var expireAt = createdAt.AddMinutes(15);

        var url = CreateGateway().CreateRedirect(new PaymentRedirectRequest(
            MerchantReference: "THB261215ABC123",
            Amount: 900_000m,
            OrderInfo: "Thanh toan khoa hoc TutorHub THB261215ABC123",
            IpAddress: "::ffff:203.0.113.5",
            CreatedAt: createdAt,
            ExpireAt: expireAt));

        url.Should().Contain("vnp_TxnRef=THB261215ABC123");
        url.Should().Contain("vnp_Amount=90000000");
        url.Should().Contain("vnp_IpAddr=203.0.113.5");
        url.Should().Contain("vnp_CreateDate=20261215100000");
        url.Should().Contain("vnp_ExpireDate=20261215101500");

        // Independent verification of the generated signature using raw BCL HMACSHA512.
        var query = url[(url.IndexOf('?') + 1)..];
        var hashMarker = "&vnp_SecureHash=";
        var splitIndex = query.IndexOf(hashMarker, StringComparison.Ordinal);
        splitIndex.Should().BeGreaterThan(0);

        var rawToSign = query[..splitIndex];
        var actualHash = query[(splitIndex + hashMarker.Length)..];
        var expectedHash = Convert.ToHexString(
            HMACSHA512.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(rawToSign)))
            .ToLowerInvariant();

        actualHash.Should().Be(expectedHash);
    }

    [Fact]
    public void VerifyAndParseCallback_ValidIndependentSignedPayload_ReturnsNormalizedResult()
    {
        var parameters = SignCallback("THB260912ABC123", 900_000m, "00", "00", "555000111");

        var result = CreateGateway().VerifyAndParseCallback(parameters);

        result.IsVerified.Should().BeTrue();
        result.Error.Should().BeNull();
        result.MerchantReference.Should().Be("THB260912ABC123");
        result.Amount.Should().Be(900_000m);
        result.IsSuccessful.Should().BeTrue();
        result.ProviderTransactionId.Should().Be("555000111");
        result.GatewayResponseCode.Should().Be("00");
    }

    [Fact]
    public void VerifyAndParseCallback_FailedGatewayResponse_IsVerifiedButNotSuccessful()
    {
        var parameters = SignCallback("THB260912ABC123", 900_000m, "24", "02", "555000111");

        var result = CreateGateway().VerifyAndParseCallback(parameters);

        result.IsVerified.Should().BeTrue();
        result.IsSuccessful.Should().BeFalse();
        result.GatewayResponseCode.Should().Be("24");
    }

    [Theory]
    [InlineData(null, "555000111")]
    [InlineData("", "555000111")]
    [InlineData("00", null)]
    [InlineData("00", "")]
    public void VerifyAndParseCallback_MissingTransactionStatusOrTransactionNo_IsRejectedAsInvalidRequest(
        string? transactionStatus, string? transactionNo)
    {
        var parameters = SignCallback("THB260912ABC123", 900_000m, "00", transactionStatus, transactionNo);

        var result = CreateGateway().VerifyAndParseCallback(parameters);

        result.IsVerified.Should().BeFalse();
        result.IsSuccessful.Should().BeFalse();
        result.Error.Should().Be(PaymentCallbackError.InvalidRequest);
    }

    [Theory]
    [InlineData("90000000.00")]
    [InlineData("-100")]
    [InlineData("0")]
    [InlineData("not-a-number")]
    public void VerifyAndParseCallback_InvalidMinorUnitAmountFormat_IsRejectedAsInvalidRequest(string badAmount)
    {
        var parameters = SignCallback("THB260912ABC123", 900_000m, "00", "00", "555000111", amountOverride: badAmount);

        var result = CreateGateway().VerifyAndParseCallback(parameters);

        result.IsVerified.Should().BeFalse();
        result.Error.Should().Be(PaymentCallbackError.InvalidRequest);
    }

    [Theory]
    [InlineData("not-hex!!")]
    [InlineData("abc")]
    [InlineData("001122")]
    public void VerifyAndParseCallback_MalformedSignatureHex_ReturnsInvalidSignatureWithoutThrowing(string badHash)
    {
        var parameters = SignCallback("THB260912ABC123", 900_000m, "00", "00", "555000111");
        parameters["vnp_SecureHash"] = badHash;

        var result = CreateGateway().VerifyAndParseCallback(parameters);

        result.IsVerified.Should().BeFalse();
        result.Error.Should().Be(PaymentCallbackError.InvalidSignature);
    }

    [Fact]
    public void VerifyAndParseCallback_TamperedPayload_ReturnsInvalidSignature()
    {
        var parameters = SignCallback("THB260912ABC123", 900_000m, "00", "00", "555000111");
        parameters["vnp_Amount"] = "100";

        var result = CreateGateway().VerifyAndParseCallback(parameters);

        result.IsVerified.Should().BeFalse();
        result.Error.Should().Be(PaymentCallbackError.InvalidSignature);
    }

    [Fact]
    public void VerifyAndParseCallback_WrongMerchant_ReturnsInvalidRequest()
    {
        var parameters = SignCallback("THB260912ABC123", 900_000m, "00", "00", "555000111", tmnOverride: "OTHER");

        var result = CreateGateway().VerifyAndParseCallback(parameters);

        result.IsVerified.Should().BeFalse();
        result.Error.Should().Be(PaymentCallbackError.InvalidRequest);
    }

    [Theory]
    [InlineData(PaymentWebhookOutcome.Success, "00")]
    [InlineData(PaymentWebhookOutcome.Duplicate, "02")]
    [InlineData(PaymentWebhookOutcome.NotFound, "01")]
    [InlineData(PaymentWebhookOutcome.InvalidAmount, "04")]
    [InlineData(PaymentWebhookOutcome.InvalidSignature, "97")]
    [InlineData(PaymentWebhookOutcome.InvalidRequest, "99")]
    public void BuildAcknowledgement_MapsOutcomesToProviderCodes(PaymentWebhookOutcome outcome, string code)
    {
        CreateGateway().BuildAcknowledgement(outcome).Code.Should().Be(code);
    }
}
