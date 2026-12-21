using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Features.Conversations.DTOs;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Conversations.SendMessage;

public class SendMessageCommandHandler : IRequestHandler<SendMessageCommand, MessageDto>
{
    private readonly ITransactionLock _transactionLock;
    private readonly IAppDbContext _dbContext;
    private readonly IClock _clock;
    private readonly ICurrentUserService _currentUserService;
    private readonly IChatNotificationService? _chatNotificationService;
    private readonly IRealtimeNotifier? _notificationService;

    public SendMessageCommandHandler(
        IAppDbContext dbContext,
        IClock clock,
        ICurrentUserService currentUserService,
        ITransactionLock transactionLock,
        IChatNotificationService? chatNotificationService = null,
        IRealtimeNotifier? notificationService = null)
    {
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
        _dbContext = dbContext;
        _clock = clock;
        _currentUserService = currentUserService;
        _chatNotificationService = chatNotificationService;
        _notificationService = notificationService;
    }

    public async Task<MessageDto> Handle(SendMessageCommand request, CancellationToken cancellationToken)
    {
        if (!_currentUserService.IsAuthenticated || !_currentUserService.UserId.HasValue)
        {
            throw new UnauthorizedException("User is not authenticated.");
        }

        var currentUserId = _currentUserService.UserId.Value;

        await using var transaction = await _transactionLock.BeginTransactionAsync(_dbContext, cancellationToken);

        var conversation = await _dbContext.Conversations
            .Include(c => c.StudentProfile)
            .Include(c => c.TutorProfile)
            .FirstOrDefaultAsync(c => c.Id == request.ConversationId, cancellationToken);

        if (conversation == null)
        {
            throw new NotFoundException("Conversation", request.ConversationId);
        }

        // Participant check
        var isStudent = conversation.StudentProfile != null && conversation.StudentProfile.UserId == currentUserId;
        var isTutor = conversation.TutorProfile != null && conversation.TutorProfile.UserId == currentUserId;

        if (!isStudent && !isTutor)
        {
            throw new ForbiddenException("Only conversation participants can send messages.");
        }

        var recipientUserId = isStudent ? conversation.TutorProfile!.UserId : conversation.StudentProfile!.UserId;

        ConversationAttachment? attachment = null;
        if (!string.IsNullOrWhiteSpace(request.AttachmentKey))
        {
            attachment = await _dbContext.ConversationAttachments.AsNoTracking()
                .FirstOrDefaultAsync(a => a.StorageKey == request.AttachmentKey &&
                    a.ConversationId == conversation.Id && a.UploadedByUserId == currentUserId,
                    cancellationToken);
            if (attachment == null)
                throw new ForbiddenException("Attachment was not uploaded to this conversation by you.");
        }

        var message = new Message
        {
            Id = Guid.NewGuid(),
            ConversationId = conversation.Id,
            SenderUserId = currentUserId,
            Content = request.Content?.Trim() ?? string.Empty,
            AttachmentKey = attachment?.StorageKey,
            AttachmentName = attachment?.FileName,
            AttachmentContentType = attachment?.ContentType,
            AttachmentSize = attachment?.Size,
            CreatedAt = _clock.UtcNow
        };

        var preview = !string.IsNullOrWhiteSpace(message.Content)
            ? message.Content
            : (!string.IsNullOrWhiteSpace(message.AttachmentName) ? $"[Attachment: {message.AttachmentName}]" : string.Empty);
        var summaryPreview = preview.Length > 100 ? preview[..100] : preview;

        if (!_transactionLock.IsPostgres(_dbContext))
            conversation.UpdateLastMessage(message.Id, summaryPreview, message.CreatedAt);

        _dbContext.Messages.Add(message);

        await _dbContext.SaveChangesAsync(cancellationToken);
        if (_transactionLock.IsPostgres(_dbContext))
        {
            // Atomic conditional UPDATE inside the same transaction: PostgreSQL compares (CreatedAt, Id)
            // using native timestamp & UUID ordering and preserves the newest message even under reversed commit order.
            await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "Conversations"
                SET "LastMessageId" = {message.Id},
                    "LastMessageAt" = {message.CreatedAt},
                    "LastMessagePreview" = {summaryPreview}
                WHERE "Id" = {conversation.Id}
                  AND ("LastMessageAt" IS NULL
                       OR "LastMessageAt" < {message.CreatedAt}
                       OR ("LastMessageAt" = {message.CreatedAt}
                           AND ("LastMessageId" IS NULL OR "LastMessageId" < {message.Id})))
                """,
                cancellationToken);
        }
        if (transaction != null)
            await transaction.CommitAsync(cancellationToken);

        var senderUser = await _dbContext.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == currentUserId, cancellationToken);

        var messageDto = new MessageDto
        {
            Id = message.Id,
            ConversationId = message.ConversationId,
            SenderUserId = currentUserId,
            SenderName = senderUser?.FullName ?? string.Empty,
            SenderAvatarUrl = senderUser?.AvatarUrl,
            Content = message.Content,
            AttachmentKey = message.AttachmentKey,
            AttachmentName = message.AttachmentName,
            AttachmentContentType = message.AttachmentContentType,
            AttachmentSize = message.AttachmentSize,
            IsRead = false,
            ReadAt = null,
            CreatedAt = message.CreatedAt
        };

        // Best-effort SignalR realtime push post-commit:
        // - ChatHub group delivers the full MessageDto to open tabs viewing this conversation.
        // - NotificationHub user target notifies all tabs/pages of recipient so inbox & badge refresh.
        if (_chatNotificationService != null)
        {
            await _chatNotificationService.SendMessageRealtimeAsync(conversation.Id, messageDto, cancellationToken);
        }

        if (_notificationService != null)
        {
            await _notificationService.SendInboxChangedAsync(recipientUserId, conversation.Id, cancellationToken);
        }

        return messageDto;
    }
}
