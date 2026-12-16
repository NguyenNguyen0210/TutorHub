using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Exceptions;

namespace TutorHub.Application.Features.Conversations.DownloadConversationAttachment;

public record DownloadConversationAttachmentQuery(Guid ConversationId, string StorageKey)
    : IRequest<ConversationAttachmentDownloadDto>;

public record ConversationAttachmentDownloadDto(Stream Stream, string DownloadFileName);

public sealed class DownloadConversationAttachmentQueryHandler
    : IRequestHandler<DownloadConversationAttachmentQuery, ConversationAttachmentDownloadDto>
{
    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUserService _currentUserService;
    private readonly IFileStorage _fileStorage;

    public DownloadConversationAttachmentQueryHandler(
        IAppDbContext dbContext,
        ICurrentUserService currentUserService,
        IFileStorage fileStorage)
    {
        _dbContext = dbContext;
        _currentUserService = currentUserService;
        _fileStorage = fileStorage;
    }

    public async Task<ConversationAttachmentDownloadDto> Handle(
        DownloadConversationAttachmentQuery request,
        CancellationToken cancellationToken)
    {
        var currentUserId = _currentUserService.UserIdOrThrow();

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
            throw new ForbiddenException("You are not authorized to download attachments from this conversation.");
        }

        if (!await _dbContext.Messages.AsNoTracking().AnyAsync(
                m => m.ConversationId == request.ConversationId && m.AttachmentKey == request.StorageKey,
                cancellationToken))
        {
            throw new NotFoundException("Attachment is not part of this conversation.");
        }

        var dbFileName = await _dbContext.ConversationAttachments
            .AsNoTracking()
            .Where(a => a.ConversationId == request.ConversationId && a.StorageKey == request.StorageKey)
            .Select(a => a.FileName)
            .FirstOrDefaultAsync(cancellationToken);

        var stream = await _fileStorage.GetAsync(request.StorageKey, cancellationToken);
        if (stream == null)
        {
            throw new NotFoundException("Attachment file not found.");
        }

        var downloadFileName = !string.IsNullOrWhiteSpace(dbFileName)
            ? Path.GetFileName(dbFileName)
            : Path.GetFileName(request.StorageKey);

        return new ConversationAttachmentDownloadDto(stream, downloadFileName);
    }
}
