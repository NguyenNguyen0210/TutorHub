using System.Text.Json.Serialization;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.Contracts.Disputes;

public record ProcessRefundCallbackRequest(
    [property: JsonRequired] TransactionStatus Outcome,
    string? ProviderReference,
    string? FailureReason
);
