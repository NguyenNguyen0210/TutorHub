using System.Text.RegularExpressions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Files;
using TutorHub.Application.Common.Security;
using TutorHub.Application.Features.Media.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Media.CompleteUpload;

public partial class CompleteUploadCommandHandler : IRequestHandler<CompleteUploadCommand, MediaDto>
{
    private readonly IAppDbContext _dbContext;
    private readonly IClock _clock;
    private readonly IObjectStorageService _storageService;
    private readonly ICurrentUserService _currentUserService;
    private readonly ILogger<CompleteUploadCommandHandler> _logger;
    private readonly MediaUrlOptions _urlOptions;

    [GeneratedRegex(@"^staging/demo-videos/(?<userId>[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})/(?<uploadId>[0-9a-fA-F]{32})\.mp4$", RegexOptions.CultureInvariant)]
    private static partial Regex StagingKeyPattern();

    public CompleteUploadCommandHandler(
        IAppDbContext dbContext,
        IClock clock,
        IObjectStorageService storageService,
        ICurrentUserService currentUserService,
        ILogger<CompleteUploadCommandHandler>? logger = null,
        IOptions<MediaUrlOptions>? mediaUrlOptions = null)
    {
        _dbContext = dbContext;
        _clock = clock;
        _storageService = storageService;
        _currentUserService = currentUserService;
        _logger = logger ?? NullLogger<CompleteUploadCommandHandler>.Instance;
        _urlOptions = mediaUrlOptions?.Value ?? new MediaUrlOptions();
    }

    public async Task<MediaDto> Handle(CompleteUploadCommand request, CancellationToken cancellationToken)
    {
        if (request.MediaType != MediaType.ServiceDemoVideo)
        {
            throw new BadRequestException("Direct upload completion is only enabled for service demo videos.");
        }

        var userId = _currentUserService.UserIdOrThrow();
        var role = _currentUserService.Role;

        if (role is not UserRole.Tutor and not UserRole.Admin)
        {
            throw new ForbiddenException("Only Tutors and Admins can upload service demo videos.");
        }

        var keyMatch = StagingKeyPattern().Match(request.ObjectKey);
        if (!keyMatch.Success ||
            !Guid.TryParse(keyMatch.Groups["userId"].Value, out var keyOwnerId) ||
            keyOwnerId != userId)
        {
            throw new ForbiddenException("Object storage key does not match an authenticated staging upload for this user.");
        }

        var uploadId = keyMatch.Groups["uploadId"].Value.ToLowerInvariant();
        var finalKey = $"tutors/{userId:D}/demo-videos/{uploadId}.mp4";

        // 1. Idempotent retry check before touching staging storage (staging may already be deleted).
        var existing = await _dbContext.Media
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.ObjectKey == finalKey, cancellationToken);

        if (existing is not null)
        {
            return await HandleExistingCompletionAsync(existing, userId, request, cancellationToken);
        }

        // 2. Inspect untrusted staging object metadata via HEAD.
        var stored = await _storageService.GetMetadataAsync(request.ObjectKey, cancellationToken);
        if (stored is null)
        {
            throw new NotFoundException("File was not found in staging storage. Please ensure direct upload succeeded.");
        }

        var originalExtension = Path.GetExtension(request.OriginalFileName);
        if (stored.Size <= 0 ||
            stored.Size > UploadLimits.ServiceDemoVideoMaxBytes ||
            stored.Size != request.FileSize ||
            !UploadLimits.ServiceDemoVideoExtensions.Contains(originalExtension, StringComparer.OrdinalIgnoreCase) ||
            !UploadLimits.ServiceDemoVideoMimeTypes.Contains(stored.ContentType, StringComparer.OrdinalIgnoreCase) ||
            !string.Equals(stored.ContentType, request.ContentType, StringComparison.OrdinalIgnoreCase))
        {
            await TryDeleteObjectAsync(request.ObjectKey, "invalid staging metadata");
            throw new BadRequestException("Uploaded file size, extension, or content type is invalid.");
        }

        // 3. Read only the header byte range from R2 and verify MP4 binary signature via FileSignatures.
        await using (var headerStream = await _storageService.DownloadRangeAsync(
            request.ObjectKey,
            from: 0,
            to: UploadLimits.HeaderInspectionBytes - 1,
            cancellationToken))
        {
            if (!FileSignatureValidator.IsValidSignature(headerStream, ".mp4", out var detectedMime) ||
                !string.Equals(detectedMime, "video/mp4", StringComparison.OrdinalIgnoreCase))
            {
                await TryDeleteObjectAsync(request.ObjectKey, "invalid MP4 binary signature");
                throw new BadRequestException("Uploaded file content does not match a supported MP4 video.");
            }
        }

        // 4. Promote staging object to final key only if ETag still matches the verified version,
        // preventing overwrites via a reused presigned PUT URL after inspection.
        await _storageService.CopyObjectAsync(
            sourceKey: request.ObjectKey,
            destinationKey: finalKey,
            expectedSourceETag: stored.ETag,
            cancellationToken);

        // 5. Persist Media record in DB with concurrent-retry and rollback protection.
        var media = new Domain.Entities.Media
        {
            Id = Guid.NewGuid(),
            ObjectKey = finalKey,
            OriginalFileName = Path.GetFileName(request.OriginalFileName),
            ContentType = "video/mp4",
            FileSize = stored.Size,
            StorageProvider = _storageService.Provider,
            MediaType = MediaType.ServiceDemoVideo,
            IsPrivate = false,
            Status = MediaStatus.Active,
            UploadedByUserId = userId,
            CreatedAt = _clock.UtcNow
        };

        try
        {
            _dbContext.Media.Add(media);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.MediaObjectKeyIndex))
        {
            // Two concurrent CompleteUpload retries raced on the same uploadId.
            if (_dbContext is DbContext efContext)
            {
                efContext.Entry(media).State = EntityState.Detached;
            }

            var committed = await _dbContext.Media
                .AsNoTracking()
                .FirstOrDefaultAsync(m => m.ObjectKey == finalKey, cancellationToken);

            if (committed is not null)
            {
                await TryDeleteObjectAsync(request.ObjectKey, "post-race staging cleanup");
                return await HandleExistingCompletionAsync(committed, userId, request, cancellationToken);
            }

            throw new ConflictException("This upload has already been completed.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist Media record for promoted ObjectKey={FinalKey}. Rolling back final object.", finalKey);
            await TryDeleteObjectAsync(finalKey, "DB persistence rollback");
            throw;
        }

        // 6. Best-effort cleanup of staging object (R2 Lifecycle Rule expires any leftovers).
        await TryDeleteObjectAsync(request.ObjectKey, "post-commit staging cleanup");

        return await BuildMediaDtoAsync(media, cancellationToken);
    }

    private async Task<MediaDto> HandleExistingCompletionAsync(
        Domain.Entities.Media existing,
        Guid userId,
        CompleteUploadCommand request,
        CancellationToken cancellationToken)
    {
        if (existing.UploadedByUserId != userId ||
            existing.Status != MediaStatus.Active ||
            existing.MediaType != MediaType.ServiceDemoVideo ||
            existing.FileSize != request.FileSize ||
            !string.Equals(existing.ContentType, request.ContentType, StringComparison.OrdinalIgnoreCase))
        {
            throw new ConflictException("Upload completion conflicts with an existing media record.");
        }

        return await BuildMediaDtoAsync(existing, cancellationToken);
    }

    private async Task<MediaDto> BuildMediaDtoAsync(Domain.Entities.Media media, CancellationToken cancellationToken)
    {
        var accessUrl = await _storageService.GenerateDownloadUrlAsync(
            media.ObjectKey,
            _urlOptions.VideoExpiration,
            cancellationToken);

        return new MediaDto(
            Id: media.Id,
            ObjectKey: media.ObjectKey,
            OriginalFileName: media.OriginalFileName,
            FileSize: media.FileSize,
            ContentType: media.ContentType,
            MediaType: media.MediaType,
            IsPrivate: media.IsPrivate,
            AccessUrl: accessUrl,
            CreatedAt: media.CreatedAt
        );
    }

    private async Task TryDeleteObjectAsync(string objectKey, string reason)
    {
        try
        {
            await _storageService.DeleteAsync(objectKey, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to delete R2 object {ObjectKey} during {Reason}.", objectKey, reason);
        }
    }
}
