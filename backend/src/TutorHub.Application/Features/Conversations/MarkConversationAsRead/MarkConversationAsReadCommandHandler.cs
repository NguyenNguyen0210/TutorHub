using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;

namespace TutorHub.Application.Features.Conversations.MarkConversationAsRead;

public class MarkConversationAsReadCommandHandler : IRequestHandler<MarkConversationAsReadCommand, int>
{
    private readonly IAppDbContext _dbContext;
    private readonly IClock _clock;
    private readonly ICurrentUserService _currentUserService;
    private readonly IChatNotificationService? _chatNotificationService;
    private readonly INotificationService? _notificationService;

    public MarkConversationAsReadCommandHandler(
        IAppDbContext dbContext,
        IClock clock,
        ICurrentUserService currentUserService,
        IChatNotificationService? chatNotificationService = null,
        INotificationService? notificationService = null)
    {
        _dbContext = dbContext;
        _clock = clock;
        _currentUserService = currentUserService;
        _chatNotificationService = chatNotificationService;
        _notificationService = notificationService;
    }

    public async Task<int> Handle(MarkConversationAsReadCommand request, CancellationToken cancellationToken)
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

        if (participants.StudentUserId != currentUserId && participants.TutorUserId != currentUserId)
        {
            throw new ForbiddenException("You are not authorized to access this conversation.");
        }

        var query = _dbContext.Messages
            .Where(m => m.ConversationId == request.ConversationId
                && m.SenderUserId != currentUserId
                && !m.IsRead);

        if (request.LastReadMessageId.HasValue)
        {
            var cutoff = await _dbContext.Messages
                .AsNoTracking()
                .Where(m => m.Id == request.LastReadMessageId.Value && m.ConversationId == request.ConversationId)
                .Select(m => new { m.CreatedAt, m.Id })
                .FirstOrDefaultAsync(cancellationToken);

            if (cutoff != null)
            {
                query = query.Where(m =>
                    m.CreatedAt < cutoff.CreatedAt ||
                    (m.CreatedAt == cutoff.CreatedAt && m.Id == cutoff.Id));
            }
        }

        var now = _clock.UtcNow;
        var affected = await query.ExecuteUpdateAsync(
            setters => setters
                .SetProperty(m => m.IsRead, true)
                .SetProperty(m => m.ReadAt, now),
            cancellationToken);

        if (affected == 0)
        {
            return 0;
        }

        if (_notificationService != null)
        {
            await _notificationService.SendInboxChangedAsync(currentUserId, request.ConversationId, cancellationToken);
        }

        if (_chatNotificationService != null)
        {
            var lastReadId = request.LastReadMessageId ?? await _dbContext.Messages
                .AsNoTracking()
                .Where(m => m.ConversationId == request.ConversationId
                    && m.SenderUserId != currentUserId
                    && m.IsRead
                    && m.ReadAt == now)
                .OrderByDescending(m => m.CreatedAt)
                .ThenByDescending(m => m.Id)
                .Select(m => m.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (lastReadId != Guid.Empty)
            {
                await _chatNotificationService.SendMessageReadRealtimeAsync(
                    request.ConversationId,
                    lastReadId,
                    currentUserId,
                    cancellationToken);
            }
        }

        return affected;
    }
}
