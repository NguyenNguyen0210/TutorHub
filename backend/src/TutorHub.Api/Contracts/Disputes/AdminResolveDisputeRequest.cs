using System.Text.Json.Serialization;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.Contracts.Disputes;

public record AdminResolveDisputeRequest(
    [property: JsonRequired] DisputeResolutionDecision Decision,
    decimal? CustomRefundAmount,
    string AdminNotes
);
