using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Conversations.DownloadConversationAttachment;
using TutorHub.Application.Features.Conversations.DTOs;
using TutorHub.Application.Features.Conversations.GetConversationMessages;
using TutorHub.Application.Features.Conversations.GetMyConversations;
using TutorHub.Application.Features.Conversations.GetOrCreateConversation;
using TutorHub.Application.Features.Conversations.GetUnreadConversationCount;
using TutorHub.Application.Features.Conversations.MarkConversationAsRead;
using TutorHub.Application.Features.Conversations.SendMessage;
using TutorHub.Application.Features.Conversations.UploadConversationAttachment;

namespace TutorHub.Api.Controllers;

[ApiController]
[Route("api/v1/conversations")]
[Authorize]
public class ConversationsController : ControllerBase
{
    private readonly ISender _sender;

    public ConversationsController(ISender sender)
    {
        _sender = sender;
    }

    /// <summary>
    /// Get or create a 1-to-1 conversation with target user.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<ConversationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetOrCreateConversation(
        [FromBody] GetOrCreateConversationCommand command,
        CancellationToken cancellationToken)
    {
        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<ConversationDto>.SuccessResult(result, "Conversation retrieved successfully."));
    }

    /// <summary>
    /// Get my conversations list with keyset cursor pagination.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<CursorPagedResult<ConversationDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetMyConversations(
        [FromQuery] string? cursor,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await _sender.Send(new GetMyConversationsQuery(cursor, pageSize), cancellationToken);
        return Ok(ApiResponse<CursorPagedResult<ConversationDto>>.SuccessResult(result));
    }

    /// <summary>
    /// Get count of conversations with unread incoming messages for current user.
    /// </summary>
    [HttpGet("unread-count")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetUnreadCount(CancellationToken cancellationToken = default)
    {
        var count = await _sender.Send(new GetUnreadConversationCountQuery(), cancellationToken);
        return Ok(ApiResponse<object>.SuccessResult(new { unreadCount = count }, "Unread conversation count retrieved successfully."));
    }

    /// <summary>
    /// Open a conversation, including an empty one, for its participants only.
    /// </summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ApiResponse<ConversationDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetConversation(Guid id, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new GetMyConversationsQuery(ConversationId: id), cancellationToken);
        var conversation = result.Items.FirstOrDefault()
            ?? throw new NotFoundException("Conversation", id);
        return Ok(ApiResponse<ConversationDto>.SuccessResult(conversation));
    }

    /// <summary>
    /// Get messages in a conversation with keyset cursor pagination.
    /// </summary>
    [HttpGet("{id:guid}/messages")]
    [ProducesResponseType(typeof(ApiResponse<CursorPagedResult<MessageDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetConversationMessages(
        [FromRoute] Guid id,
        [FromQuery] string? cursor,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var result = await _sender.Send(new GetConversationMessagesQuery(id, cursor, pageSize), cancellationToken);
        return Ok(ApiResponse<CursorPagedResult<MessageDto>>.SuccessResult(result));
    }

    /// <summary>
    /// Send a message in a conversation.
    /// </summary>
    [HttpPost("{id:guid}/messages")]
    [ProducesResponseType(typeof(ApiResponse<MessageDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SendMessage(
        [FromRoute] Guid id,
        [FromBody] SendMessageRequest request,
        CancellationToken cancellationToken)
    {
        var command = new SendMessageCommand(
            id,
            request.Content,
            request.AttachmentKey);

        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<MessageDto>.SuccessResult(result, "Message sent successfully."));
    }

    /// <summary>
    /// Upload an attachment file for a conversation message.
    /// </summary>
    [HttpPost("{id:guid}/messages/attachment")]
    [ProducesResponseType(typeof(ApiResponse<AttachmentUploadResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UploadAttachment(
        [FromRoute] Guid id,
        IFormFile? file,
        CancellationToken cancellationToken)
    {
        await using var stream = file?.OpenReadStream();
        var dto = await _sender.Send(
            new UploadConversationAttachmentCommand(
                id,
                file?.FileName ?? string.Empty,
                file?.Length ?? 0,
                stream),
            cancellationToken);

        var result = new AttachmentUploadResult
        {
            StorageKey = dto.StorageKey,
            FileName = dto.FileName,
            ContentType = dto.ContentType,
            Size = dto.Size
        };

        return Ok(ApiResponse<AttachmentUploadResult>.SuccessResult(result, "File uploaded successfully."));
    }

    /// <summary>
    /// Download/access an attachment file for a conversation message.
    /// </summary>
    [HttpGet("{id:guid}/messages/attachments/{storageKey}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DownloadAttachment(
        [FromRoute] Guid id,
        [FromRoute] string storageKey,
        CancellationToken cancellationToken)
    {
        var result = await _sender.Send(
            new DownloadConversationAttachmentQuery(id, storageKey),
            cancellationToken);

        Response.Headers.CacheControl = "private, no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(result.Stream, "application/octet-stream", result.DownloadFileName);
    }

    /// <summary>
    /// Mark unread incoming messages in a conversation as read.
    /// </summary>
    [HttpPut("{id:guid}/read")]
    [ProducesResponseType(typeof(ApiResponse<int>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MarkAsRead(
        [FromRoute] Guid id,
        [FromQuery] Guid? lastReadMessageId = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _sender.Send(new MarkConversationAsReadCommand(id, lastReadMessageId), cancellationToken);
        return Ok(ApiResponse<int>.SuccessResult(result, $"{result} messages marked as read."));
    }
}

public class SendMessageRequest
{
    public string Content { get; set; } = string.Empty;
    public string? AttachmentKey { get; set; }
}

public class AttachmentUploadResult
{
    public string StorageKey { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long Size { get; set; }
}
