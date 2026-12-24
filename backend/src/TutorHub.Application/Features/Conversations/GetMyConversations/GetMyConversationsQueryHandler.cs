using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Common.Search;
using TutorHub.Application.Features.Conversations.DTOs;

namespace TutorHub.Application.Features.Conversations.GetMyConversations;

public class GetMyConversationsQueryHandler : IRequestHandler<GetMyConversationsQuery, CursorPagedResult<ConversationDto>>
{
    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUserService _currentUserService;

    public GetMyConversationsQueryHandler(
        IAppDbContext dbContext,
        ICurrentUserService currentUserService)
    {
        _dbContext = dbContext;
        _currentUserService = currentUserService;
    }

    public async Task<CursorPagedResult<ConversationDto>> Handle(GetMyConversationsQuery request, CancellationToken cancellationToken)
    {
        if (!_currentUserService.IsAuthenticated || !_currentUserService.UserId.HasValue)
        {
            throw new UnauthorizedException("User is not authenticated.");
        }

        var currentUserId = _currentUserService.UserId.Value;

        // Direct participant-only lookup uses PK + single backward index seek on IX_Messages_ConversationFeed.
        if (request.ConversationId.HasValue)
        {
            var conversationId = request.ConversationId.Value;
            var direct = await _dbContext.Conversations
                .AsNoTracking()
                .Where(c => c.Id == conversationId
                    && ((c.StudentProfile != null && c.StudentProfile.UserId == currentUserId)
                        || (c.TutorProfile != null && c.TutorProfile.UserId == currentUserId)))
                .Select(c => new
                {
                    c.Id,
                    c.StudentProfileId,
                    StudentUserId = c.StudentProfile.UserId,
                    StudentName = c.StudentProfile.User != null ? c.StudentProfile.User.FullName : string.Empty,
                    StudentAvatarUrl = c.StudentProfile.User != null ? c.StudentProfile.User.AvatarUrl : null,
                    c.TutorProfileId,
                    TutorUserId = c.TutorProfile.UserId,
                    TutorName = c.TutorProfile.User != null ? c.TutorProfile.User.FullName : string.Empty,
                    TutorAvatarUrl = c.TutorProfile.User != null ? c.TutorProfile.User.AvatarUrl : null,
                    c.CreatedAt,
                    UnreadCount = _dbContext.Messages.Count(m =>
                        m.ConversationId == c.Id && m.SenderUserId != currentUserId && !m.IsRead)
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (direct == null)
            {
                return CursorPagedResult<ConversationDto>.Create(Array.Empty<ConversationDto>(), null, false);
            }

            var lastMessage = await _dbContext.Messages
                .AsNoTracking()
                .Where(m => m.ConversationId == conversationId)
                .OrderByDescending(m => m.CreatedAt)
                .ThenByDescending(m => m.Id)
                .Select(m => new
                {
                    m.Id,
                    m.CreatedAt,
                    Content = m.Content.Length > 100 ? m.Content.Substring(0, 100) : m.Content
                })
                .FirstOrDefaultAsync(cancellationToken);

            var directDto = new ConversationDto
            {
                Id = direct.Id,
                StudentProfileId = direct.StudentProfileId,
                StudentUserId = direct.StudentUserId,
                StudentName = direct.StudentName,
                StudentAvatarUrl = direct.StudentAvatarUrl,
                TutorProfileId = direct.TutorProfileId,
                TutorUserId = direct.TutorUserId,
                TutorName = direct.TutorName,
                TutorAvatarUrl = direct.TutorAvatarUrl,
                CreatedAt = direct.CreatedAt,
                LastMessageId = lastMessage?.Id,
                LastMessageAt = lastMessage?.CreatedAt,
                LastMessagePreview = lastMessage != null
                    ? ConversationDto.FormatPreview(lastMessage.Content)
                    : null,
                UnreadCount = direct.UnreadCount
            };

            return CursorPagedResult<ConversationDto>.Create([directDto], null, false);
        }

        // Resolve both profile IDs in one PK lookup so PostgreSQL uses IX_Conversations_Student / IX_Conversations_Tutor.
        var profiles = await _dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == currentUserId)
            .Select(u => new
            {
                StudentProfileId = u.StudentProfile != null ? (Guid?)u.StudentProfile.Id : null,
                TutorProfileId = u.TutorProfile != null ? (Guid?)u.TutorProfile.Id : null
            })
            .FirstOrDefaultAsync(cancellationToken);

        var studentProfileId = profiles?.StudentProfileId;
        var tutorProfileId = profiles?.TutorProfileId;

        if (!studentProfileId.HasValue && !tutorProfileId.HasValue)
        {
            return CursorPagedResult<ConversationDto>.Create(Array.Empty<ConversationDto>(), null, false);
        }

        var baseQuery = _dbContext.Conversations.AsNoTracking();
        if (studentProfileId.HasValue && tutorProfileId.HasValue)
        {
            var sId = studentProfileId.Value;
            var tId = tutorProfileId.Value;
            baseQuery = baseQuery.Where(c => c.StudentProfileId == sId || c.TutorProfileId == tId);
        }
        else if (studentProfileId.HasValue)
        {
            var sId = studentProfileId.Value;
            baseQuery = baseQuery.Where(c => c.StudentProfileId == sId);
        }
        else
        {
            var tId = tutorProfileId!.Value;
            baseQuery = baseQuery.Where(c => c.TutorProfileId == tId);
        }

        if (request.UnreadOnly)
        {
            baseQuery = baseQuery.Where(c => _dbContext.Messages.Any(m =>
                m.ConversationId == c.Id && m.SenderUserId != currentUserId && !m.IsRead));
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var trimmedSearch = request.Search.Trim();
            if (trimmedSearch.Length > 160)
            {
                throw new BadRequestException("Từ khóa tìm kiếm tối đa 160 ký tự.");
            }

            var pattern = VietnameseSearch.BuildContainsPattern(trimmedSearch);
            baseQuery = baseQuery.Where(c =>
                (c.StudentProfile.UserId == currentUserId
                    && c.TutorProfile.User != null
                    && EF.Functions.Like(VietnameseSearch.UnaccentImmutable(c.TutorProfile.User.FullName)!.ToLower(), pattern, @"\"))
                || (c.TutorProfile.UserId == currentUserId
                    && c.StudentProfile.User != null
                    && EF.Functions.Like(VietnameseSearch.UnaccentImmutable(c.StudentProfile.User.FullName)!.ToLower(), pattern, @"\")));
        }

        // Use scalar subqueries on IX_Messages_ConversationFeed (ConversationId, CreatedAt, Id)
        // so PostgreSQL never builds a global ROW_NUMBER() window over the whole Messages table.
        var query = baseQuery
            .Select(c => new
            {
                c.Id,
                c.StudentProfileId,
                StudentUserId = c.StudentProfile.UserId,
                StudentName = c.StudentProfile.User != null ? c.StudentProfile.User.FullName : string.Empty,
                StudentAvatarUrl = c.StudentProfile.User != null ? c.StudentProfile.User.AvatarUrl : null,
                c.TutorProfileId,
                TutorUserId = c.TutorProfile.UserId,
                TutorName = c.TutorProfile.User != null ? c.TutorProfile.User.FullName : string.Empty,
                TutorAvatarUrl = c.TutorProfile.User != null ? c.TutorProfile.User.AvatarUrl : null,
                c.CreatedAt,
                LastMessageAt = _dbContext.Messages
                    .Where(m => m.ConversationId == c.Id)
                    .Max(m => (DateTime?)m.CreatedAt),
                LastMessageId = _dbContext.Messages
                    .Where(m => m.ConversationId == c.Id)
                    .OrderByDescending(m => m.CreatedAt)
                    .ThenByDescending(m => m.Id)
                    .Select(m => (Guid?)m.Id)
                    .FirstOrDefault()
            })
            .Where(x => x.LastMessageAt.HasValue);

        // Parse cursor if provided: "{lastMessageAtUtcTicks}_{conversationId}"
        if (TimeGuidCursor.TryDecode(request.Cursor, out var cursorLastMessageAt, out var cursorId))
        {
            if (!cursorLastMessageAt.HasValue)
            {
                return CursorPagedResult<ConversationDto>.Create(Array.Empty<ConversationDto>(), null, false);
            }

            var cursorAt = cursorLastMessageAt.Value;
            query = query.Where(x =>
                x.LastMessageAt < cursorAt ||
                (x.LastMessageAt == cursorAt && x.Id.CompareTo(cursorId) < 0));
        }

        var pageSize = Math.Clamp(request.PageSize, 1, 50);

        var rows = await query
            .OrderByDescending(x => x.LastMessageAt)
            .ThenByDescending(x => x.Id)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > pageSize;
        var pageRows = hasMore ? rows.Take(pageSize).ToList() : rows;

        if (pageRows.Count == 0)
        {
            return CursorPagedResult<ConversationDto>.Create(Array.Empty<ConversationDto>(), null, false);
        }

        // Batch-load latest message previews by primary key (<= 50 rows) and unread counts for the page only.
        var lastMessageIds = pageRows
            .Where(r => r.LastMessageId.HasValue)
            .Select(r => r.LastMessageId!.Value)
            .ToList();

        var latestMessages = await _dbContext.Messages
            .AsNoTracking()
            .Where(m => lastMessageIds.Contains(m.Id))
            .Select(m => new
            {
                m.Id,
                m.CreatedAt,
                Content = m.Content.Length > 100 ? m.Content.Substring(0, 100) : m.Content
            })
            .ToDictionaryAsync(m => m.Id, cancellationToken);

        var conversationIds = pageRows.Select(c => c.Id).ToList();
        var unreadCounts = await _dbContext.Messages
            .AsNoTracking()
            .Where(m => conversationIds.Contains(m.ConversationId) && m.SenderUserId != currentUserId && !m.IsRead)
            .GroupBy(m => m.ConversationId)
            .Select(g => new { ConversationId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ConversationId, x => x.Count, cancellationToken);

        var dtos = pageRows.Select(row =>
        {
            var latest = row.LastMessageId.HasValue && latestMessages.TryGetValue(row.LastMessageId.Value, out var msg)
                ? msg
                : null;

            return new ConversationDto
            {
                Id = row.Id,
                StudentProfileId = row.StudentProfileId,
                StudentUserId = row.StudentUserId,
                StudentName = row.StudentName,
                StudentAvatarUrl = row.StudentAvatarUrl,
                TutorProfileId = row.TutorProfileId,
                TutorUserId = row.TutorUserId,
                TutorName = row.TutorName,
                TutorAvatarUrl = row.TutorAvatarUrl,
                CreatedAt = row.CreatedAt,
                LastMessageId = latest?.Id ?? row.LastMessageId,
                LastMessageAt = latest?.CreatedAt ?? row.LastMessageAt,
                LastMessagePreview = latest != null
                    ? ConversationDto.FormatPreview(latest.Content)
                    : null,
                UnreadCount = unreadCounts.GetValueOrDefault(row.Id, 0)
            };
        }).ToList();

        string? nextCursor = null;
        if (hasMore)
        {
            var lastItem = dtos[^1];
            nextCursor = TimeGuidCursor.Encode(lastItem.LastMessageAt, lastItem.Id);
        }

        return CursorPagedResult<ConversationDto>.Create(dtos, nextCursor, hasMore);
    }
}
