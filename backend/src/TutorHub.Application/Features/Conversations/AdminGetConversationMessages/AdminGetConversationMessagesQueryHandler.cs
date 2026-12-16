using System.Text;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Common.Exceptions;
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

        var conversation = await _dbContext.Conversations
            .AsNoTracking()
            .Where(scope.Match).FirstOrDefaultAsync(c => c.Id == request.ConversationId, cancellationToken);

        if (conversation == null)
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

        if (!string.IsNullOrWhiteSpace(request.Cursor))
        {
            if (TryParseCursor(request.Cursor, out var cursorCreatedAt, out var cursorId))
            {
                query = query.Where(m => 
                    m.CreatedAt < cursorCreatedAt ||
                    (m.CreatedAt == cursorCreatedAt && m.Id.CompareTo(cursorId) < 0));
            }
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
            nextCursor = CreateCursor(lastItem.CreatedAt, lastItem.Id);
        }

        await _audit.LogAsync(action: "ADMIN_CONVERSATION_INSPECTED", entityName: "Conversation",
            entityId: request.ConversationId.ToString(), userId: adminUserId,
            newValues: new { operationalReason = request.OperationalReason.Trim(), returnedCount = dtos.Count, request.DisputeId, request.ReportId, from = scope.From, to = scope.To },
            cancellationToken: cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return CursorPagedResult<MessageDto>.Create(dtos, nextCursor, hasMore);
    }

    private static string CreateCursor(DateTime createdAt, Guid id)
    {
        var raw = $"{createdAt.Ticks}_{id}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
    }

    private static bool TryParseCursor(string cursor, out DateTime createdAt, out Guid id)
    {
        createdAt = DateTime.MinValue;
        id = Guid.Empty;
        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            var parts = decoded.Split('_');
            if (parts.Length != 2) return false;

            if (long.TryParse(parts[0], out var ticks))
            {
                createdAt = new DateTime(ticks, DateTimeKind.Utc);
                return Guid.TryParse(parts[1], out id);
            }

            return false;
        }
        catch
        {
            return false;
        }
    }
}
