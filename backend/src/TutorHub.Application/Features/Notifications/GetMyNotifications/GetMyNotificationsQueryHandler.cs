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
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Conversations.DTOs;
using TutorHub.Application.Features.Notifications.DTOs;

namespace TutorHub.Application.Features.Notifications.GetMyNotifications;

public class GetMyNotificationsQueryHandler : IRequestHandler<GetMyNotificationsQuery, CursorPagedResult<NotificationDto>>
{
    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUserService _currentUserService;

    public GetMyNotificationsQueryHandler(
        IAppDbContext dbContext,
        ICurrentUserService currentUserService)
    {
        _dbContext = dbContext;
        _currentUserService = currentUserService;
    }

    public async Task<CursorPagedResult<NotificationDto>> Handle(GetMyNotificationsQuery request, CancellationToken cancellationToken)
    {
        if (!_currentUserService.IsAuthenticated || !_currentUserService.UserId.HasValue)
        {
            throw new UnauthorizedException("User is not authenticated.");
        }

        var currentUserId = _currentUserService.UserId.Value;

        var query = _dbContext.Notifications
            .AsNoTracking()
            .VisibleToUser(currentUserId);

        if (request.UnreadOnly.HasValue && request.UnreadOnly.Value)
        {
            query = query.Where(n => !n.IsRead);
        }

        if (TimeGuidCursor.TryDecode(request.Cursor, out var time, out var cursorId) && time is DateTime cursorCreatedAt)
        {
            query = query.Where(n =>
                n.CreatedAt < cursorCreatedAt ||
                (n.CreatedAt == cursorCreatedAt && n.Id.CompareTo(cursorId) < 0));
        }

        var pageSize = Math.Clamp(request.PageSize, 1, 100);

        var notifications = await query
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.Id)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = notifications.Count > pageSize;
        var items = notifications.Take(pageSize).ToList();

        var dtos = items.Select(n => new NotificationDto
        {
            Id = n.Id,
            UserId = n.UserId,
            Title = n.Title,
            Message = n.Message,
            Type = n.Type,
            DeepLink = n.DeepLink,
            IsRead = n.IsRead,
            ReadAt = n.ReadAt,
            IsCritical = n.IsCritical,
            EventId = n.EventId,
            DeduplicationKey = n.DeduplicationKey,
            CreatedAt = n.CreatedAt
        }).ToList();

        string? nextCursor = null;
        if (hasMore && items.Count > 0)
        {
            var lastItem = items[^1];
            nextCursor = TimeGuidCursor.Encode(lastItem.CreatedAt, lastItem.Id);
        }

        return CursorPagedResult<NotificationDto>.Create(dtos, nextCursor, hasMore);
    }
}
