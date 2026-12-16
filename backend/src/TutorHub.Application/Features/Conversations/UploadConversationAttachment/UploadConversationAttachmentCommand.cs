using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Security;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Conversations.UploadConversationAttachment;

public record UploadConversationAttachmentCommand(
    Guid ConversationId,
    string FileName,
    long FileLength,
    Stream? FileStream) : IRequest<ConversationAttachmentUploadDto>;

public record ConversationAttachmentUploadDto(
    string StorageKey,
    string FileName,
    string ContentType,
    long Size);

public sealed class UploadConversationAttachmentCommandHandler
    : IRequestHandler<UploadConversationAttachmentCommand, ConversationAttachmentUploadDto>
{
    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUserService _currentUserService;
    private readonly IFileStorage _fileStorage;
    private readonly IClock _clock;

    public UploadConversationAttachmentCommandHandler(
        IAppDbContext dbContext,
        ICurrentUserService currentUserService,
        IFileStorage fileStorage,
        IClock clock)
    {
        _dbContext = dbContext;
        _currentUserService = currentUserService;
        _fileStorage = fileStorage;
        _clock = clock;
    }

    public async Task<ConversationAttachmentUploadDto> Handle(
        UploadConversationAttachmentCommand request,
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
            throw new ForbiddenException("You are not authorized to upload attachments to this conversation.");
        }

        if (request.FileStream == null || request.FileLength <= 0)
        {
            throw new BadRequestException("No file provided.");
        }

        if (request.FileLength > IFileStorage.MaxAttachmentSizeBytes)
        {
            throw new BadRequestException(
                $"File size exceeds maximum limit of {IFileStorage.MaxAttachmentSizeBytes / (1024 * 1024)} MB.");
        }

        var ext = Path.GetExtension(request.FileName).ToLowerInvariant();
        if (!FileSignatureValidator.IsValidSignature(request.FileStream, ext, out var detectedMime) ||
            !IFileStorage.AllowedMimeTypes.Contains(detectedMime))
        {
            throw new BadRequestException(
                "Unsupported file format or invalid binary signature. Allowed formats: JPEG, PNG, WEBP, GIF, PDF, TXT.");
        }

        var storageKey = await _fileStorage.SaveAsync(request.FileStream, request.FileName, detectedMime, cancellationToken);
        var fileName = Path.GetFileName(request.FileName);
        if (fileName.Length > 256)
        {
            fileName = fileName[..256];
        }

        _dbContext.ConversationAttachments.Add(new ConversationAttachment
        {
            StorageKey = storageKey,
            ConversationId = request.ConversationId,
            UploadedByUserId = currentUserId,
            FileName = fileName,
            ContentType = detectedMime,
            Size = request.FileLength,
            CreatedAt = _clock.UtcNow
        });

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            try
            {
                await _fileStorage.DeleteAsync(storageKey, CancellationToken.None);
            }
            catch
            {
                // Best-effort orphan cleanup when DB persistence fails.
            }

            throw;
        }

        return new ConversationAttachmentUploadDto(storageKey, fileName, detectedMime, request.FileLength);
    }
}
