using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TutorHub.Api.Contracts.StudentWallets;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.StudentWallets.AdminAdjustWallet;
using TutorHub.Application.Features.StudentWallets.AdminConfirmTopUp;
using TutorHub.Application.Features.StudentWallets.AdminFindStudentWallets;
using TutorHub.Application.Features.StudentWallets.AdminGetTopUpRequests;
using TutorHub.Application.Features.StudentWallets.AdminRejectTopUp;
using TutorHub.Application.Features.StudentWallets.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.Controllers.Admin;

[ApiController]
[Route("api/v1/admin/student-wallets")]
[Route("api/v1/admin/wallets")]
[Authorize(Roles = "Admin")]
public class AdminStudentWalletController : ControllerBase
{
    private readonly ISender _sender;

    public AdminStudentWalletController(ISender sender)
    {
        _sender = sender;
    }

    [HttpGet]
    public async Task<IActionResult> FindWallets([FromQuery] string search = "", [FromQuery] int pageNumber = 1, CancellationToken cancellationToken = default)
    {
        var result = await _sender.Send(new AdminFindStudentWalletsQuery(search, pageNumber), cancellationToken);
        return Ok(ApiResponse<PagedResult<AdminStudentWalletDto>>.SuccessResult(result));
    }

    /// <summary>
    /// Get paginated list of student top-up requests (Admin only).
    /// </summary>
    [HttpGet("top-ups")]
    [ProducesResponseType(typeof(ApiResponse<PagedResult<TopUpRequestDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTopUpRequests(
        [FromQuery] TopUpRequestStatus? status,
        [FromQuery] string? search = null,
        [FromQuery] Guid? recordId = null,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] bool reviewableOnly = false,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminGetTopUpRequestsQuery(status, pageNumber, pageSize, search, recordId, reviewableOnly);
        var result = await _sender.Send(query, cancellationToken);
        return Ok(ApiResponse<PagedResult<TopUpRequestDto>>.SuccessResult(result, "Top-up requests retrieved successfully."));
    }

    /// <summary>
    /// Confirm student top-up request and credit wallet balance atomically (Admin only).
    /// </summary>
    [HttpPost("top-ups/{id:guid}/confirm")]
    [ProducesResponseType(typeof(ApiResponse<TopUpRequestDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ConfirmTopUp(
        [FromRoute] Guid id,
        [FromBody] AdminConfirmTopUpRequest? request,
        CancellationToken cancellationToken)
    {
        var command = new AdminConfirmTopUpCommand(id, request?.AdminNote);
        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<TopUpRequestDto>.SuccessResult(result, "Top-up request confirmed and balance credited."));
    }

    /// <summary>
    /// Reject student top-up request with reason (Admin only).
    /// </summary>
    [HttpPost("top-ups/{id:guid}/reject")]
    [ProducesResponseType(typeof(ApiResponse<TopUpRequestDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RejectTopUp(
        [FromRoute] Guid id,
        [FromBody] AdminRejectTopUpRequest request,
        CancellationToken cancellationToken)
    {
        var command = new AdminRejectTopUpCommand(id, request.Reason);
        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<TopUpRequestDto>.SuccessResult(result, "Top-up request rejected."));
    }

    /// <summary>
    /// Admin financial adjustment on student wallet (credit/debit with reason and audit trail).
    /// </summary>
    [HttpPost("adjust")]
    [ProducesResponseType(typeof(ApiResponse<StudentWalletDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AdjustWallet(
        [FromBody] AdminAdjustStudentWalletRequest request,
        CancellationToken cancellationToken)
    {
        if (!request.ExpectedAvailableBalance.HasValue)
            return BadRequest(ApiResponse<object>.FailureResult("Vui lòng kiểm tra số dư ví trước khi xác nhận điều chỉnh."));
        var command = new AdminAdjustStudentWalletCommand(
            request.StudentWalletId,
            request.Amount,
            request.Direction,
            request.Reason,
            request.ReferenceId,
            request.ExpectedAvailableBalance);
        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<StudentWalletDto>.SuccessResult(result, "Student wallet balance adjusted successfully."));
    }
}
