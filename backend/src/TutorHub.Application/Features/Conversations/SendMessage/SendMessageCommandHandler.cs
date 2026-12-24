using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Features.Conversations.DTOs;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Conversations.SendMessage;

public class SendMessageCommandHandler : IRequestHandler<SendMessageCommand, MessageDto>
{
    private readonly IAppDbContext _dbContext;
    private readonly IClock _clock;
    private readonly ICurrentUserService _currentUserService;
    private readonly IRealtimeNotifier? _realtimeNotifier;

    public SendMessageCommandHandler(
        IAppDbContext dbContext,
        IClock clock,
        ICurrentUserService currentUserService,
        IRealtimeNotifier? realtimeNotifier = null)
    {
        _dbContext = dbContext;
        _clock = clock;
        _currentUserService = currentUserService;
        _realtimeNotifier = realtimeNotifier;
    }

    public async Task<MessageDto> Handle(SendMessageCommand request, CancellationToken cancellationToken)
    {
        if (!_currentUserService.IsAuthenticated || !_currentUserService.UserId.HasValue)
        {
            throw new UnauthorizedException("User is not authenticated.");
        }

        var currentUserId = _currentUserService.UserId.Value;

        var conversation = await _dbContext.Conversations
            .AsNoTracking()
            .Where(c => c.Id == request.ConversationId)
            .Select(c => new
            {
                c.Id,
                StudentUserId = c.StudentProfile != null ? c.StudentProfile.UserId : Guid.Empty,
                StudentName = c.StudentProfile != null && c.StudentProfile.User != null ? c.StudentProfile.User.FullName : null,
                StudentAvatarUrl = c.StudentProfile != null && c.StudentProfile.User != null ? c.StudentProfile.User.AvatarUrl : null,
                TutorUserId = c.TutorProfile != null ? c.TutorProfile.UserId : Guid.Empty,
                TutorName = c.TutorProfile != null && c.TutorProfile.User != null ? c.TutorProfile.User.FullName : null,
                TutorAvatarUrl = c.TutorProfile != null && c.TutorProfile.User != null ? c.TutorProfile.User.AvatarUrl : null
            })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("Conversation", request.ConversationId);

        var isStudent = conversation.StudentUserId == currentUserId;
        var isTutor = conversation.TutorUserId == currentUserId;

        if (!isStudent && !isTutor)
        {
            throw new ForbiddenException("Only conversation participants can send messages.");
        }

        var recipientUserId = isStudent ? conversation.TutorUserId : conversation.StudentUserId;
        var senderName = (isStudent ? conversation.StudentName : conversation.TutorName) ?? string.Empty;
        var senderAvatarUrl = isStudent ? conversation.StudentAvatarUrl : conversation.TutorAvatarUrl;

        var message = new Message
        {
            Id = Guid.NewGuid(),
            ConversationId = conversation.Id,
            SenderUserId = currentUserId,
            Content = request.Content.Trim(),
            CreatedAt = _clock.UtcNow
        };

        _dbContext.Messages.Add(message);
        await _dbContext.SaveChangesAsync(cancellationToken);

        var messageDto = new MessageDto
        {
            Id = message.Id,
            ConversationId = message.ConversationId,
            SenderUserId = currentUserId,
            SenderName = senderName,
            SenderAvatarUrl = senderAvatarUrl,
            Content = message.Content,
            IsRead = false,
            ReadAt = null,
            CreatedAt = message.CreatedAt
        };

        // Best-effort SignalR realtime push strictly after EF Core commits the message.
        if (_realtimeNotifier != null)
        {
            await _realtimeNotifier.SendMessageRealtimeAsync([currentUserId, recipientUserId], messageDto, cancellationToken);
        }

        return messageDto;
    }
}
