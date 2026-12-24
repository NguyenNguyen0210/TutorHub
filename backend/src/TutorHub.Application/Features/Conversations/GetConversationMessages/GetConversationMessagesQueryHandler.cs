using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Models;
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

        var participants = await _dbContext.Conversations
            .AsNoTracking()
            .Where(c => c.Id == request.ConversationId)
            .Select(c => new
            {
                StudentUserId = c.StudentProfile != null ? c.StudentProfile.UserId : Guid.Empty,
                TutorUserId = c.TutorProfile != null ? c.TutorProfile.UserId : Guid.Empty
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (participants == null)
        {
            throw new NotFoundException($"Conversation with ID '{request.ConversationId}' not found.");
        }

        // Participant authorization check
        if (participants.StudentUserId != currentUserId && participants.TutorUserId != currentUserId)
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

        var projected = await query
            .OrderByDescending(m => m.CreatedAt)
            .ThenByDescending(m => m.Id)
            .Take(pageSize + 1)
            .Select(m => new MessageDto
            {
                Id = m.Id,
                ConversationId = m.ConversationId,
                SenderUserId = m.SenderUserId,
                SenderName = m.SenderUser != null ? m.SenderUser.FullName : string.Empty,
                SenderAvatarUrl = m.SenderUser != null ? m.SenderUser.AvatarUrl : null,
                Content = m.Content,
                IsRead = m.IsRead,
                ReadAt = m.ReadAt,
                CreatedAt = m.CreatedAt
            })
            .ToListAsync(cancellationToken);

        var hasMore = projected.Count > pageSize;
        var dtos = hasMore ? projected.Take(pageSize).ToList() : projected;

        string? nextCursor = null;
        if (hasMore && dtos.Count > 0)
        {
            var lastItem = dtos[^1];
            nextCursor = TimeGuidCursor.Encode(lastItem.CreatedAt, lastItem.Id);
        }

        return CursorPagedResult<MessageDto>.Create(dtos, nextCursor, hasMore);
    }
}
