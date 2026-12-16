using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Notifications.GetMyNotifications;
using TutorHub.Application.Features.Notifications.GetNotification;
using TutorHub.Application.Features.Notifications.GetUnreadNotificationCount;
using TutorHub.Application.Features.Notifications.MarkAllNotificationsAsRead;
using TutorHub.Application.Features.Notifications.MarkNotificationAsRead;

namespace TutorHub.Api.Controllers;

[ApiController]
[Route("api/v1/notifications")]
[Authorize]
public class NotificationsController : ControllerBase
{
    private readonly IMediator _mediator;

    public NotificationsController(IMediator mediator)
    {
        _mediator = mediator;
    }

    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetMyNotifications(
        [FromQuery] bool? unreadOnly,
        [FromQuery] string? cursor,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var query = new GetMyNotificationsQuery(unreadOnly, cursor, pageSize);
        var result = await _mediator.Send(query, cancellationToken);
        return Ok(ApiResponse<object>.SuccessResult(result, "Notifications retrieved successfully."));
    }

    [HttpGet("unread-count")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetUnreadCount(CancellationToken cancellationToken = default)
    {
        var query = new GetUnreadNotificationCountQuery();
        var count = await _mediator.Send(query, cancellationToken);
        return Ok(ApiResponse<object>.SuccessResult(new { unreadCount = count }, "Unread count retrieved successfully."));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetNotification(Guid id, CancellationToken cancellationToken = default)
    {
        var item = await _mediator.Send(new GetNotificationQuery(id), cancellationToken);
        return Ok(ApiResponse<object>.SuccessResult(item));
    }

    [HttpPatch("{id:guid}/read")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MarkAsRead(Guid id, CancellationToken cancellationToken = default)
    {
        var command = new MarkNotificationAsReadCommand(id);
        var result = await _mediator.Send(command, cancellationToken);
        return Ok(ApiResponse<object>.SuccessResult(new { success = result }, "Notification marked as read."));
    }

    [HttpPatch("read-all")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> MarkAllAsRead(CancellationToken cancellationToken = default)
    {
        var command = new MarkAllNotificationsAsReadCommand();
        var count = await _mediator.Send(command, cancellationToken);
        return Ok(ApiResponse<object>.SuccessResult(new { markedCount = count }, "All notifications marked as read."));
    }
}
