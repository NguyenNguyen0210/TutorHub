using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Conversations.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Conversations.AdminGetConversations;

public class AdminGetConversationsQueryHandler : IRequestHandler<AdminGetConversationsQuery, CursorPagedResult<ConversationDto>>
{
    private readonly IAppDbContext _dbContext;
    private readonly IClock _clock;
    private readonly IAuditLogService _audit;
    private readonly ICurrentUserService _currentUserService;
    private readonly ILogger<AdminGetConversationsQueryHandler> _logger;

    public AdminGetConversationsQueryHandler(
        IAppDbContext dbContext, IClock clock,
        ICurrentUserService currentUserService,
        ILogger<AdminGetConversationsQueryHandler> logger, IAuditLogService audit)
    {
        _dbContext = dbContext;
        _clock = clock;
        _currentUserService = currentUserService;
        _logger = logger;
        _audit = audit;
    }

    public async Task<CursorPagedResult<ConversationDto>> Handle(AdminGetConversationsQuery request, CancellationToken cancellationToken)
    {
        if (!_currentUserService.IsAuthenticated || !_currentUserService.UserId.HasValue)
        {
            throw new UnauthorizedException("User is not authenticated.");
        }

        if (_currentUserService.Role != UserRole.Admin)
        {
            throw new ForbiddenException("Only administrators can access all conversations.");
        }

        if (string.IsNullOrWhiteSpace(request.OperationalReason) || request.OperationalReason.Trim().Length < 5)
        {
            throw new BadRequestException("A valid operational reason (at least 5 characters) is required.");
        }

        var scope = await ConversationInvestigationScope.CreateAsync(_dbContext, request.DisputeId, request.ReportId, request.FromDate, request.ToDate, cancellationToken);
        var adminUserId = _currentUserService.UserId.Value;

        // Structured Operational Security Logging
        _logger.LogInformation(
            "AdminOperationalAccess: Admin {AdminUserId} queried conversations list. Reason: {OperationalReason}, Timestamp: {Timestamp}",
            adminUserId,
            request.OperationalReason.Trim(),
            _clock.UtcNow);

        // Derive latest message strictly within [scope.From, scope.To) using scalar subqueries on IX_Messages_ConversationFeed.
        var query = _dbContext.Conversations
            .AsNoTracking()
            .Where(scope.Match)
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
                    .Where(m => m.ConversationId == c.Id && m.CreatedAt >= scope.From && m.CreatedAt < scope.To)
                    .Max(m => (DateTime?)m.CreatedAt),
                LastMessageId = _dbContext.Messages
                    .Where(m => m.ConversationId == c.Id && m.CreatedAt >= scope.From && m.CreatedAt < scope.To)
                    .OrderByDescending(m => m.CreatedAt)
                    .ThenByDescending(m => m.Id)
                    .Select(m => (Guid?)m.Id)
                    .FirstOrDefault()
            })
            .Where(x => x.LastMessageAt.HasValue);

        var hasCursor = TimeGuidCursor.TryDecode(request.Cursor, out var cursorLastMessageAt, out var cursorId);
        var dtos = new List<ConversationDto>();
        string? nextCursor = null;
        var hasMore = false;

        if (!hasCursor || cursorLastMessageAt.HasValue)
        {
            if (hasCursor && cursorLastMessageAt.HasValue)
            {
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

            hasMore = rows.Count > pageSize;
            var pageRows = hasMore ? rows.Take(pageSize).ToList() : rows;

            var lastMessageIds = pageRows
                .Where(r => r.LastMessageId.HasValue)
                .Select(r => r.LastMessageId!.Value)
                .ToList();

            var latestMessages = lastMessageIds.Count == 0
                ? new Dictionary<Guid, LatestMessageSummary>()
                : await _dbContext.Messages
                    .AsNoTracking()
                    .Where(m => lastMessageIds.Contains(m.Id))
                    .Select(m => new LatestMessageSummary(
                        m.Id,
                        m.CreatedAt,
                        m.Content.Length > 100 ? m.Content.Substring(0, 100) : m.Content))
                    .ToDictionaryAsync(m => m.Id, cancellationToken);

            dtos = pageRows.Select(row =>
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
                    UnreadCount = 0
                };
            }).ToList();

            if (hasMore && dtos.Count > 0)
            {
                var lastItem = dtos[^1];
                nextCursor = TimeGuidCursor.Encode(lastItem.LastMessageAt, lastItem.Id);
            }
        }

        await _audit.LogAsync(action: "ADMIN_CONVERSATION_INSPECTED", entityName: "Conversation",
            entityId: "list", userId: adminUserId,
            newValues: new { operationalReason = request.OperationalReason.Trim(), returnedCount = dtos.Count, request.DisputeId, request.ReportId, from = scope.From, to = scope.To },
            cancellationToken: cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return CursorPagedResult<ConversationDto>.Create(dtos, nextCursor, hasMore);
    }

    private sealed record LatestMessageSummary(Guid Id, DateTime CreatedAt, string Content);
}
