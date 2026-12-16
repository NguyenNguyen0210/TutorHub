using System.Text.Json.Serialization;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Disputes.AdminMoveDisputeUnderReview;
using TutorHub.Application.Features.Disputes.AdminResolveDispute;
using TutorHub.Application.Features.Disputes.AdminProcessRefundCallback;
using TutorHub.Application.Features.Disputes.DTOs;
using TutorHub.Application.Features.Disputes.AdminGetDisputeInvestigation;
using TutorHub.Application.Features.Disputes.AdminGetDisputes;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.Controllers.Admin;

[ApiController]
[Authorize(Roles = "Admin")]
[Route("api/v1/admin/disputes")]
public class AdminDisputesController : ControllerBase
{
    private readonly ISender _sender;

    public AdminDisputesController(ISender sender)
    {
        _sender = sender;
    }

    /// <summary>
    /// Admin: List disputes with optional status filter and pagination.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<AdminDisputeListResponseDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDisputes(
        [FromQuery] DisputeStatus? status = null,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminGetDisputesQuery(status, pageNumber, pageSize, search);
        var result = await _sender.Send(query, cancellationToken);
        return Ok(ApiResponse<AdminDisputeListResponseDto>.SuccessResult(result, "Disputes retrieved successfully."));
    }

    /// <summary>
    /// Admin: Get 360-degree investigation packet for a dispute.
    /// </summary>
    [HttpGet("{id:guid}/investigation")]
    [ProducesResponseType(typeof(ApiResponse<DisputeInvestigationDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetInvestigation(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        var query = new AdminGetDisputeInvestigationQuery(id);
        var result = await _sender.Send(query, cancellationToken);
        return Ok(ApiResponse<DisputeInvestigationDto>.SuccessResult(result, "Investigation details retrieved successfully."));
    }

    /// <summary>
    /// Admin: Transition dispute to UnderReview.
    /// </summary>
    [HttpPost("{id:guid}/under-review")]
    [ProducesResponseType(typeof(ApiResponse<DisputeDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> MoveUnderReview(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        var command = new AdminMoveDisputeUnderReviewCommand(id);
        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<DisputeDto>.SuccessResult(result, "Dispute is now under active review."));
    }

    /// <summary>
    /// Admin: Terminal dispute resolution with financial settlement and transaction adjustments.
    /// </summary>
    [HttpPost("{id:guid}/allocation-preview")]
    public async Task<IActionResult> PreviewAllocation(Guid id, [FromBody] AdminResolveDisputeRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new AdminPreviewDisputeQuery(id, request.Decision, request.CustomRefundAmount), cancellationToken);
        return Ok(ApiResponse<DisputeAllocationPreviewDto>.SuccessResult(result));
    }

    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary(CancellationToken cancellationToken) =>
        Ok(ApiResponse<AdminDisputeSummaryDto>.SuccessResult(await _sender.Send(new AdminDisputeSummaryQuery(), cancellationToken)));

    [HttpPost("{id:guid}/resolve")]
    [TutorHub.Api.Idempotency.Idempotent(RequireKey = true)]
    [ProducesResponseType(typeof(ApiResponse<DisputeDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ResolveDispute(
        [FromRoute] Guid id,
        [FromBody] AdminResolveDisputeRequest request,
        CancellationToken cancellationToken)
    {
        var command = new AdminResolveDisputeCommand(
            DisputeId: id,
            Decision: request.Decision,
            CustomRefundAmount: request.CustomRefundAmount,
            AdminNotes: request.AdminNotes
        );

        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<DisputeDto>.SuccessResult(result, "Dispute has been resolved."));
    }

    /// <summary>
    /// Admin: Process external settlement callback for student refund.
    /// </summary>
    [HttpPost("refunds/{transactionId:guid}/callback")]
    [ProducesResponseType(typeof(ApiResponse<RefundCallbackResultDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ProcessRefundCallback(
        [FromRoute] Guid transactionId,
        [FromBody] ProcessRefundCallbackRequest request,
        CancellationToken cancellationToken)
    {
        var command = new TutorHub.Application.Features.Disputes.AdminProcessRefundCallback.AdminProcessRefundCallbackCommand(
            RefundTransactionId: transactionId,
            Outcome: request.Outcome,
            ProviderReference: request.ProviderReference,
            FailureReason: request.FailureReason
        );

        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<RefundCallbackResultDto>.SuccessResult(result, result.Message));
    }
}

public record AdminResolveDisputeRequest(
    [property: JsonRequired] DisputeResolutionDecision Decision,
    decimal? CustomRefundAmount,
    string AdminNotes
);

public record ProcessRefundCallbackRequest(
    [property: JsonRequired] TransactionStatus Outcome,
    string? ProviderReference,
    string? FailureReason
);
