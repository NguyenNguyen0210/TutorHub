using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TutorHub.Api.Security;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Reports.CreateReport;
using TutorHub.Application.Features.Reports.DTOs;
using TutorHub.Application.Features.Reports.GetMyReports;

namespace TutorHub.Api.Controllers;

[ApiController]
[Authorize]
public class ReportsController : ControllerBase
{
    private readonly ISender _sender;

    public ReportsController(ISender sender)
    {
        _sender = sender;
    }

    /// <summary>
    /// Submit a conduct or policy violation report for a booking (Booking participant only).
    /// Note: For financial or session issues, please submit a formal dispute via POST /api/v1/disputes.
    /// </summary>
    [HttpPost("api/v1/bookings/{id:guid}/reports")]
    [EnableRateLimiting(ReportRateLimitPolicies.CreateReport)]
    [ProducesResponseType(typeof(ApiResponse<ReportSummaryDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateReport(
        [FromRoute] Guid id,
        [FromBody] CreateReportRequest request,
        CancellationToken cancellationToken)
    {
        var command = new CreateReportCommand(
            BookingId: id,
            Description: request.Description,
            EvidenceUrl: request.EvidenceUrl
        );

        var result = await _sender.Send(command, cancellationToken);

        return StatusCode(
            StatusCodes.Status201Created,
            ApiResponse<ReportSummaryDto>.SuccessResult(result, "Violation report submitted successfully and is awaiting Trust & Safety review.")
        );
    }

    /// <summary>
    /// Get paginated list of dispute reports submitted by the authenticated user.
    /// </summary>
    [HttpGet("api/v1/reports/me")]
    [ProducesResponseType(typeof(ApiResponse<PagedResult<UserReportDetailDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetMyReports(
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] Guid? reportId = null,
        CancellationToken cancellationToken = default)
    {
        var query = new GetMyReportsQuery(pageNumber, pageSize, reportId);
        var result = await _sender.Send(query, cancellationToken);

        return Ok(ApiResponse<PagedResult<UserReportDetailDto>>.SuccessResult(result, "Your dispute reports retrieved successfully."));
    }
}
