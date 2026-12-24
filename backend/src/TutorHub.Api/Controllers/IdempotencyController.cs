using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TutorHub.Api.Idempotency;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Common.Models;

namespace TutorHub.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/idempotency")]
public class IdempotencyController(IIdempotencyStore store) : ControllerBase
{
    [HttpGet("outcome")]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<RequestOutcome>), StatusCodes.Status200OK)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<ApiResponse<RequestOutcome>>> GetOutcome(
        [Required, MaxLength(128), FromHeader(Name = IdempotentAttribute.IdempotencyKeyHeader)] string key,
        [Required, MaxLength(256), FromQuery] string endpoint,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var userId))
            return Unauthorized();

        if (endpoint.StartsWith("/api/v1/admin/", StringComparison.OrdinalIgnoreCase) && !User.IsInRole("Admin"))
            return Forbid();

        var outcome = await store.GetOutcomeAsync(userId, key.Trim(), endpoint, cancellationToken);
        return Ok(ApiResponse<RequestOutcome>.SuccessResult(outcome));
    }
}
