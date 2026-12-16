using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Features.Conversations.DTOs;

namespace TutorHub.Application.Features.Conversations.GetConversationMessages;

public class GetConversationMessagesQueryHandler : IRequestHandler<GetConversationMessagesQuery, CursorPagedResult<MessageDto>>
{
    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUserService _currentUserService;

    public GetConversationMessagesQueryHandler(
        IAppDbContext dbContext,
        ICurrentUserService currentUserService)
    {
        _dbContext = dbContext;
        _currentUserService = currentUserService;
    }

    public async Task<CursorPagedResult<MessageDto>> Handle(GetConversationMessagesQuery request, CancellationToken cancellationToken)
    {
        if (!_currentUserService.IsAuthenticated || !_currentUserService.UserId.HasValue)
        {
            throw new UnauthorizedException("User is not authenticated.");
        }

        var currentUserId = _currentUserService.UserId.Value;

        var conversation = await _dbContext.Conversations
            .Include(c => c.StudentProfile)
            .Include(c => c.TutorProfile)
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == request.ConversationId, cancellationToken);

        if (conversation == null)
        {
            throw new NotFoundException($"Conversation with ID '{request.ConversationId}' not found.");
        }

        // Participant Authorization check
        var isStudent = conversation.StudentProfile != null && conversation.StudentProfile.UserId == currentUserId;
        var isTutor = conversation.TutorProfile != null && conversation.TutorProfile.UserId == currentUserId;

        if (!isStudent && !isTutor)
        {
            throw new ForbiddenException("You are not authorized to view messages in this conversation.");
        }

        var query = _dbContext.Messages
            .AsNoTracking()
            .Where(m => m.ConversationId == request.ConversationId);

        if (TimeGuidCursor.TryDecode(request.Cursor, out var time, out var cursorId) && time is DateTime cursorCreatedAt)
        {
            query = query.Where(m =>
                m.CreatedAt < cursorCreatedAt ||
                (m.CreatedAt == cursorCreatedAt && m.Id.CompareTo(cursorId) < 0));
        }

        var pageSize = Math.Clamp(request.PageSize, 1, 100);

        var messages = await query
            .OrderByDescending(m => m.CreatedAt)
            .ThenByDescending(m => m.Id)
            .Take(pageSize + 1)
            .Include(m => m.SenderUser)
            .ToListAsync(cancellationToken);

        var hasMore = messages.Count > pageSize;
        var items = messages.Take(pageSize).ToList();

        var dtos = items.Select(m => new MessageDto
        {
            Id = m.Id,
            ConversationId = m.ConversationId,
            SenderUserId = m.SenderUserId,
            SenderName = m.SenderUser?.FullName ?? string.Empty,
            SenderAvatarUrl = m.SenderUser?.AvatarUrl,
            Content = m.Content,
            AttachmentKey = m.AttachmentKey,
            AttachmentName = m.AttachmentName,
            AttachmentContentType = m.AttachmentContentType,
            AttachmentSize = m.AttachmentSize,
            IsRead = m.IsRead,
            ReadAt = m.ReadAt,
            CreatedAt = m.CreatedAt
        }).ToList();

        string? nextCursor = null;
        if (hasMore && items.Count > 0)
        {
            var lastItem = items[^1];
            nextCursor = TimeGuidCursor.Encode(lastItem.CreatedAt, lastItem.Id);
        }

        return CursorPagedResult<MessageDto>.Create(dtos, nextCursor, hasMore);
    }
}
