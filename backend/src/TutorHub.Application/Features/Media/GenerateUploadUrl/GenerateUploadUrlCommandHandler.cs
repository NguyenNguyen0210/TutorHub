using MediatR;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Files;
using TutorHub.Application.Features.Media.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Media.GenerateUploadUrl;

public class GenerateUploadUrlCommandHandler : IRequestHandler<GenerateUploadUrlCommand, UploadUrlDto>
{
    private readonly IObjectStorageService _storageService;
    private readonly ICurrentUserService _currentUserService;
    private readonly MediaUrlOptions _urlOptions;

    public GenerateUploadUrlCommandHandler(
        IObjectStorageService storageService,
        ICurrentUserService currentUserService,
        IOptions<MediaUrlOptions>? mediaUrlOptions = null)
    {
        _storageService = storageService;
        _currentUserService = currentUserService;
        _urlOptions = mediaUrlOptions?.Value ?? new MediaUrlOptions();
    }

    public async Task<UploadUrlDto> Handle(GenerateUploadUrlCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();
        var role = _currentUserService.Role;

        if (request.MediaType != MediaType.ServiceDemoVideo)
        {
            throw new BadRequestException("Direct presigned upload is only enabled for service demo videos. Upload smaller files via /media/upload.");
        }

        if (role is not UserRole.Tutor and not UserRole.Admin)
        {
            throw new ForbiddenException("Only Tutors and Admins can upload service demo videos.");
        }

        // Write direct client PUTs into a dedicated staging prefix; CompleteUpload validates
        // the exact ETag and promotes the object into the final key. Abandoned staging objects
        // are expired automatically by a Cloudflare R2 Lifecycle Rule on prefix "staging/".
        var uploadId = Guid.NewGuid().ToString("N");
        var stagingKey = $"staging/demo-videos/{userId:D}/{uploadId}.mp4";

        var expirationMinutes = _urlOptions.PresignedUrlExpirationMinutes;
        var uploadUrl = await _storageService.GenerateUploadUrlAsync(
            stagingKey,
            "video/mp4",
            request.EstimatedSize,
            TimeSpan.FromMinutes(expirationMinutes),
            cancellationToken
        );

        return new UploadUrlDto(
            UploadUrl: uploadUrl,
            ObjectKey: stagingKey,
            ExpiresInMinutes: expirationMinutes
        );
    }
}
