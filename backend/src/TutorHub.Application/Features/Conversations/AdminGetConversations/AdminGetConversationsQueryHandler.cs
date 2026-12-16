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

        var query = _dbContext.Conversations.AsNoTracking().Where(scope.Match)
            .Where(c => _dbContext.Messages.Any(m => m.ConversationId == c.Id && m.CreatedAt >= scope.From && m.CreatedAt < scope.To));

        if (!string.IsNullOrWhiteSpace(request.Cursor))
        {
            if (TryParseCursor(request.Cursor, out var cursorLastMessageAt, out var cursorId))
            {
                if (cursorLastMessageAt.HasValue)
                {
                    query = query.Where(c => 
                        c.LastMessageAt == null ||
                        c.LastMessageAt < cursorLastMessageAt.Value ||
                        (c.LastMessageAt == cursorLastMessageAt.Value && c.Id.CompareTo(cursorId) < 0));
                }
                else
                {
                    query = query.Where(c => c.LastMessageAt == null && c.Id.CompareTo(cursorId) < 0);
                }
            }
        }

        var pageSize = Math.Clamp(request.PageSize, 1, 50);

        var conversations = await query
            .OrderByDescending(c => c.LastMessageAt.HasValue)
            .ThenByDescending(c => c.LastMessageAt)
            .ThenByDescending(c => c.Id)
            .Take(pageSize + 1)
            .Include(c => c.StudentProfile).ThenInclude(sp => sp.User)
            .Include(c => c.TutorProfile).ThenInclude(tp => tp.User)
            .ToListAsync(cancellationToken);

        var hasMore = conversations.Count > pageSize;
        var items = conversations.Take(pageSize).ToList();

        var dtos = items.Select(c => new ConversationDto
        {
            Id = c.Id,
            StudentProfileId = c.StudentProfileId,
            StudentUserId = c.StudentProfile.UserId,
            StudentName = c.StudentProfile.User?.FullName ?? string.Empty,
            StudentAvatarUrl = c.StudentProfile.User?.AvatarUrl,
            TutorProfileId = c.TutorProfileId,
            TutorUserId = c.TutorProfile.UserId,
            TutorName = c.TutorProfile.User?.FullName ?? string.Empty,
            TutorAvatarUrl = c.TutorProfile.User?.AvatarUrl,
            CreatedAt = c.CreatedAt,
            LastMessageId = c.LastMessageAt >= scope.From && c.LastMessageAt < scope.To ? c.LastMessageId : null,
            LastMessageAt = c.LastMessageAt >= scope.From && c.LastMessageAt < scope.To ? c.LastMessageAt : null,
            LastMessagePreview = c.LastMessageAt >= scope.From && c.LastMessageAt < scope.To ? c.LastMessagePreview : null,
            UnreadCount = 0
        }).ToList();

        string? nextCursor = null;
        if (hasMore && items.Count > 0)
        {
            var lastItem = items[^1];
            nextCursor = CreateCursor(lastItem.LastMessageAt, lastItem.Id);
        }

        await _audit.LogAsync(action: "ADMIN_CONVERSATION_INSPECTED", entityName: "Conversation",
            entityId: "list", userId: adminUserId,
            newValues: new { operationalReason = request.OperationalReason.Trim(), returnedCount = dtos.Count, request.DisputeId, request.ReportId, from = scope.From, to = scope.To },
            cancellationToken: cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return CursorPagedResult<ConversationDto>.Create(dtos, nextCursor, hasMore);
    }

    private static string CreateCursor(DateTime? lastMessageAt, Guid id)
    {
        var raw = $"{lastMessageAt?.Ticks.ToString() ?? "null"}_{id}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
    }

    private static bool TryParseCursor(string cursor, out DateTime? lastMessageAt, out Guid id)
    {
        lastMessageAt = null;
        id = Guid.Empty;
        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            var parts = decoded.Split('_');
            if (parts.Length != 2) return false;

            if (parts[0] != "null" && long.TryParse(parts[0], out var ticks))
            {
                lastMessageAt = new DateTime(ticks, DateTimeKind.Utc);
            }

            return Guid.TryParse(parts[1], out id);
        }
        catch
        {
            return false;
        }
    }
}
