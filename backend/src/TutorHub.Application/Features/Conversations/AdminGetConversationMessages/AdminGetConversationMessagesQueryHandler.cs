using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Conversations.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Conversations.AdminGetConversationMessages;

public class AdminGetConversationMessagesQueryHandler : IRequestHandler<AdminGetConversationMessagesQuery, CursorPagedResult<MessageDto>>
{
    private readonly IAppDbContext _dbContext;
    private readonly IClock _clock;
    private readonly IAuditLogService _audit;
    private readonly ICurrentUserService _currentUserService;
    private readonly ILogger<AdminGetConversationMessagesQueryHandler> _logger;

    public AdminGetConversationMessagesQueryHandler(
        IAppDbContext dbContext, IClock clock,
        ICurrentUserService currentUserService,
        ILogger<AdminGetConversationMessagesQueryHandler> logger, IAuditLogService audit)
    {
        _dbContext = dbContext;
        _clock = clock;
        _currentUserService = currentUserService;
        _logger = logger;
        _audit = audit;
    }

    public async Task<CursorPagedResult<MessageDto>> Handle(AdminGetConversationMessagesQuery request, CancellationToken cancellationToken)
    {
        if (!_currentUserService.IsAuthenticated || !_currentUserService.UserId.HasValue)
        {
            throw new UnauthorizedException("User is not authenticated.");
        }

        if (_currentUserService.Role != UserRole.Admin)
        {
            throw new ForbiddenException("Only administrators can access conversation messages via admin endpoint.");
        }

        if (string.IsNullOrWhiteSpace(request.OperationalReason) || request.OperationalReason.Trim().Length < 5)
        {
            throw new BadRequestException("A valid operational reason (at least 5 characters) is required.");
        }

        var scope = await ConversationInvestigationScope.CreateAsync(_dbContext, request.DisputeId, request.ReportId, request.FromDate, request.ToDate, cancellationToken);
        var adminUserId = _currentUserService.UserId.Value;

        var existsInScope = await _dbContext.Conversations
            .AsNoTracking()
            .Where(scope.Match)
            .AnyAsync(c => c.Id == request.ConversationId, cancellationToken);

        if (!existsInScope)
        {
            throw new NotFoundException($"Conversation with ID '{request.ConversationId}' not found.");
        }

        // Structured Operational Security Logging
        _logger.LogInformation(
            "AdminOperationalAccess: Admin {AdminUserId} queried messages for Conversation {ConversationId}. Reason: {OperationalReason}, Timestamp: {Timestamp}",
            adminUserId,
            request.ConversationId,
            request.OperationalReason.Trim(),
            _clock.UtcNow);

        var query = _dbContext.Messages
            .AsNoTracking()
            .Where(m => m.ConversationId == request.ConversationId && m.CreatedAt >= scope.From && m.CreatedAt < scope.To);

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

        await _audit.LogAsync(action: "ADMIN_CONVERSATION_INSPECTED", entityName: "Conversation",
            entityId: request.ConversationId.ToString(), userId: adminUserId,
            newValues: new { operationalReason = request.OperationalReason.Trim(), returnedCount = dtos.Count, request.DisputeId, request.ReportId, from = scope.From, to = scope.To },
            cancellationToken: cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return CursorPagedResult<MessageDto>.Create(dtos, nextCursor, hasMore);
    }
}
