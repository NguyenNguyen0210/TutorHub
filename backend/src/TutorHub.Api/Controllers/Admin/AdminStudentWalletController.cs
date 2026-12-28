using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TutorHub.Api.Contracts.StudentWallets;
using TutorHub.Api.Contracts.Wallets;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.StudentWallets.AdminAdjustWallet;
using TutorHub.Application.Features.StudentWallets.AdminConfirmTopUp;
using TutorHub.Application.Features.StudentWallets.AdminRejectTopUp;
using TutorHub.Application.Features.StudentWallets.DTOs;
using TutorHub.Application.Features.StudentWallets.AdminGetStudentWithdrawals;
using TutorHub.Application.Features.StudentWallets.AdminGetTopUpRequests;
using TutorHub.Application.Features.Wallets.CompleteWithdrawal;
using TutorHub.Application.Features.Wallets.DTOs;
using TutorHub.Application.Features.Wallets.FailWithdrawal;
using TutorHub.Application.Features.Wallets.ProcessWithdrawal;
using TutorHub.Domain.Enums;
using TutorHub.Api.Idempotency;
using TutorHub.Application.Features.StudentWallets.AdminFindStudentWallets;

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
    /// Get paginated list of student withdrawal requests (Admin only).
    /// </summary>
    [HttpGet("withdrawals")]
    [ProducesResponseType(typeof(ApiResponse<PagedResult<StudentWithdrawalDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetWithdrawals(
        [FromQuery] WithdrawalStatus? status,
        [FromQuery] Guid? recordId = null,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminGetStudentWithdrawalsQuery(status, pageNumber, pageSize, recordId);
        var result = await _sender.Send(query, cancellationToken);
        return Ok(ApiResponse<PagedResult<StudentWithdrawalDto>>.SuccessResult(result, "Withdrawal requests retrieved successfully."));
    }

    /// <summary>
    /// Mark pending student withdrawal as processing (Admin only).
    /// </summary>
    [HttpPost("withdrawals/{id:guid}/process")]
    [ProducesResponseType(typeof(ApiResponse<StudentWithdrawalDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ProcessWithdrawal(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        var command = new ProcessWithdrawalCommand(id, ExpectedOwnerRole: UserRole.Student);
        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<StudentWithdrawalDto>.SuccessResult(ToStudentWithdrawalDto(result), "Withdrawal marked as processing."));
    }

    /// <summary>
    /// Complete student withdrawal and finalize debit (Admin only).
    /// </summary>
    [HttpPost("withdrawals/{id:guid}/complete")]
    [Idempotent]
    [ProducesResponseType(typeof(ApiResponse<StudentWithdrawalDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CompleteWithdrawal(
        [FromRoute] Guid id,
        [FromBody] CompleteWithdrawalRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.BankTransferReference))
            return BadRequest(ApiResponse<object>.FailureResult("Vui lòng nhập mã giao dịch chuyển khoản để đối soát."));

        var command = new CompleteWithdrawalCommand(
            id,
            request.BankTransferReference,
            request.ReconciliationNote,
            ExpectedOwnerRole: UserRole.Student);
        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<StudentWithdrawalDto>.SuccessResult(ToStudentWithdrawalDto(result), "Withdrawal completed successfully."));
    }

    /// <summary>
    /// Fail student withdrawal and release reserved balance back to available (Admin only).
    /// </summary>
    [HttpPost("withdrawals/{id:guid}/fail")]
    [ProducesResponseType(typeof(ApiResponse<StudentWithdrawalDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> FailWithdrawal(
        [FromRoute] Guid id,
        [FromBody] AdminFailWithdrawalRequest request,
        CancellationToken cancellationToken)
    {
        var command = new FailWithdrawalCommand(id, request.Reason, ExpectedOwnerRole: UserRole.Student);
        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<StudentWithdrawalDto>.SuccessResult(ToStudentWithdrawalDto(result), "Withdrawal failed and funds returned to student available balance."));
    }

    private static StudentWithdrawalDto ToStudentWithdrawalDto(WithdrawalDto dto) => new()
    {
        Id = dto.Id,
        StudentWalletId = dto.WalletId,
        Amount = dto.Amount,
        Status = dto.Status,
        BankName = dto.BankName,
        BankCode = dto.BankCode,
        AccountNumber = dto.AccountNumber,
        AccountHolderName = dto.AccountHolderName,
        Note = dto.Note,
        RequestedAt = dto.RequestedAt,
        ProcessedAt = dto.ProcessedAt,
        FailureReason = dto.FailureReason
    };

    /// <summary>
    /// Admin financial adjustment on student wallet (credit/debit with reason and audit trail).
    /// </summary>
    [HttpPost("adjust")]
    [Idempotent]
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
