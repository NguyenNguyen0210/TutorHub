using MediatR;
using Microsoft.Extensions.Logging;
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

namespace TutorHub.Application.Features.Media.UploadMedia;

public class UploadMediaCommandHandler : IRequestHandler<UploadMediaCommand, MediaDto>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IObjectStorageService _storageService;
    private readonly ILogger<UploadMediaCommandHandler> _logger;
    private readonly ICurrentUserService _currentUserService;
    private readonly MediaUrlOptions _urlOptions;

    public UploadMediaCommandHandler(
        IAppDbContext context,
        IClock clock,
        IObjectStorageService storageService,
        ILogger<UploadMediaCommandHandler> logger,
        ICurrentUserService currentUserService,
        IOptions<MediaUrlOptions>? mediaUrlOptions = null)
    {
        _context = context;
        _clock = clock;
        _storageService = storageService;
        _logger = logger;
        _currentUserService = currentUserService;
        _urlOptions = mediaUrlOptions?.Value ?? new MediaUrlOptions();
    }

    public async Task<MediaDto> Handle(UploadMediaCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();
        var role = _currentUserService.Role;

        if (request.MediaType == MediaType.ServiceDemoVideo)
        {
            throw new BadRequestException("Service demo videos must be uploaded directly via /media/presigned-upload-url and /media/complete-upload.");
        }

        if (request.MediaType == MediaType.ServiceCover && role is not UserRole.Tutor and not UserRole.Admin)
        {
            throw new ForbiddenException("Only Tutors and Admins can upload service covers.");
        }

        if (request.MediaType == MediaType.Certificate && role is not UserRole.Tutor and not UserRole.Admin)
        {
            throw new ForbiddenException("You do not have permission to upload certificates. Only Tutors and Admins can upload certificates.");
        }

        var ext = Path.GetExtension(request.OriginalFileName).ToLowerInvariant();

        // 1. Binary signature inspection via FileSignatures
        if (!FileSignatureValidator.IsValidSignature(request.Stream, ext, out var detectedMime))
        {
            throw new BadRequestException($"File binary signature does not match declared extension '{ext}' or contains invalid file header.");
        }

        if (request.MediaType is MediaType.Avatar or MediaType.ServiceCover &&
            !UploadLimits.PublicImageMimeTypes.Contains(detectedMime, StringComparer.OrdinalIgnoreCase))
        {
            throw new BadRequestException("Public images must be JPG, PNG or WebP images.");
        }

        if (!UploadLimits.MediaMimeTypes.Contains(detectedMime, StringComparer.OrdinalIgnoreCase))
        {
            throw new BadRequestException("Unsupported file format.");
        }

        // 2. Determine Privacy & Partitioned Object Storage Key
        var isPrivate = request.MediaType is not MediaType.Avatar and not MediaType.ServiceCover;

        var now = _clock.UtcNow;
        var uniqueId = Guid.NewGuid().ToString("N");
        var storedFileName = $"{uniqueId}{ext}";
        var objectKey = request.MediaType switch
        {
            MediaType.Avatar => $"profiles/{userId}/avatar/{storedFileName}",
            MediaType.ServiceCover => $"tutors/{userId}/covers/{storedFileName}",
            MediaType.Certificate => $"tutors/{userId}/documents/{storedFileName}",
            MediaType.DisputeEvidence => $"reports/{userId}/attachments/{storedFileName}",
            _ => $"general/{userId}/{now:yyyy}/{now:MM}/{storedFileName}"
        };

        // 3. Upload to object storage
        var storedResult = await _storageService.UploadAsync(
            stream: request.Stream,
            objectKey: objectKey,
            contentType: detectedMime,
            cancellationToken: cancellationToken
        );

        // 4. Save Media entity in DB with orphan-object rollback guard
        var media = new Domain.Entities.Media
        {
            Id = Guid.NewGuid(),
            ObjectKey = storedResult.ObjectKey,
            OriginalFileName = Path.GetFileName(request.OriginalFileName),
            ContentType = detectedMime,
            FileSize = storedResult.Size > 0 ? storedResult.Size : request.FileSize,
            StorageProvider = _storageService.Provider,
            MediaType = request.MediaType,
            IsPrivate = isPrivate,
            Status = MediaStatus.Active,
            UploadedByUserId = userId,
            CreatedAt = now
        };

        try
        {
            _context.Media.Add(media);
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist Media record in DB for ObjectKey={ObjectKey}. Rolling back orphaned storage object.", objectKey);

            try
            {
                await _storageService.DeleteAsync(objectKey, CancellationToken.None);
            }
            catch (Exception rollbackEx)
            {
                _logger.LogError(rollbackEx, "Failed to rollback orphaned storage object ObjectKey={ObjectKey}", objectKey);
            }

            throw;
        }

        // 5. Generate short-lived download URL from configured lifetime
        var accessUrl = await _storageService.GenerateDownloadUrlAsync(media.ObjectKey, _urlOptions.DefaultExpiration, cancellationToken);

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
}
