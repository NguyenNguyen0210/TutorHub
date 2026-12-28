using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TutorHub.Api.Contracts.Media;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Files;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Media.CompleteUpload;
using TutorHub.Application.Features.Media.DeleteMedia;
using TutorHub.Application.Features.Media.DTOs;
using TutorHub.Application.Features.Media.GenerateUploadUrl;
using TutorHub.Application.Features.Media.GetMediaUrl;
using TutorHub.Application.Features.Media.UploadMedia;
using TutorHub.Domain.Enums;
using TutorHub.Application.Features.Media.GetPublicAvatar;
using TutorHub.Application.Features.Media.GetPublicCover;
using TutorHub.Application.Features.Media.GetPublicDemoVideo;

namespace TutorHub.Api.Controllers;

[ApiController]
[Route("api/v1/media")]
public class MediaController : ControllerBase
{
    private readonly ISender _sender;

    public MediaController(ISender sender)
    {
        _sender = sender;
    }

    /// <summary>Stable public service-cover URL; never exposes private documents.</summary>
    [AllowAnonymous]
    [HttpGet("{id:guid}/cover")]
    public async Task<IActionResult> GetPublicCover(Guid id, CancellationToken cancellationToken)
    {
        var url = await _sender.Send(new GetPublicCoverQuery(id), cancellationToken);
        // Signed URL stays valid longer than 5 minutes; short private browser cache avoids
        // repeated redirect DB lookups on every render without exposing URLs to shared caches.
        Response.Headers.CacheControl = "private, max-age=300";
        return Redirect(url);
    }

    /// <summary>Stable public avatar URL. Private documents are never served here.</summary>
    [AllowAnonymous]
    [HttpGet("{id:guid}/avatar")]
    public async Task<IActionResult> GetPublicAvatar(Guid id, CancellationToken cancellationToken)
    {
        var url = await _sender.Send(new GetPublicAvatarQuery(id), cancellationToken);
        Response.Headers.CacheControl = "private, max-age=300";
        return Redirect(url);
    }

    /// <summary>
    /// Public playback URL for a service package demo video. Returns a 302 to a
    /// short-lived signed storage URL so the raw object key never leaks.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("{id:guid}/demo-video")]
    public async Task<IActionResult> GetPublicDemoVideo(Guid id, CancellationToken cancellationToken)
    {
        var url = await _sender.Send(new GetPublicDemoVideoQuery(id), cancellationToken);
        // The signed target is valid for 60 minutes; cache just long enough to
        // avoid a redirect round-trip on every playback start.
        Response.Headers.CacheControl = "private, max-age=300";
        return Redirect(url);
    }

    /// <summary>
    /// Generate a Presigned PUT URL for Frontend to upload binary directly to object storage.
    /// </summary>
    [Authorize]
    [HttpPost("presigned-upload-url")]
    [ProducesResponseType(typeof(ApiResponse<UploadUrlDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GeneratePresignedUploadUrl(
        [FromBody] GenerateUploadUrlRequest request,
        CancellationToken cancellationToken = default)
    {
        var command = new GenerateUploadUrlCommand(
            request.FileName,
            request.ContentType,
            request.EstimatedSize,
            request.MediaType);
        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<UploadUrlDto>.SuccessResult(result, "Presigned upload URL generated successfully."));
    }

    /// <summary>
    /// Confirm direct upload completion: Verifies file existence in object storage (HEAD check) and persists metadata record in Database.
    /// </summary>
    [Authorize]
    [HttpPost("complete-upload")]
    [ProducesResponseType(typeof(ApiResponse<MediaDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CompleteUpload(
        [FromBody] CompleteUploadRequest request,
        CancellationToken cancellationToken = default)
    {
        var command = new CompleteUploadCommand(
            request.ObjectKey,
            request.OriginalFileName,
            request.ContentType,
            request.FileSize,
            request.MediaType);
        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<MediaDto>.SuccessResult(result, "Upload confirmed and media metadata registered successfully."));
    }

    /// <summary>
    /// Direct API proxy upload to object storage for small files (up to 5 MB: Avatar, Cover, Certificate, General).
    /// Demo videos (up to 100 MB) use /presigned-upload-url and /complete-upload.
    /// </summary>
    [Authorize]
    [HttpPost("upload")]
    [Consumes("multipart/form-data")]
    // Small files are capped at 5 MB (+ 1 MB multipart framing overhead).
    [RequestSizeLimit(UploadLimits.MediaMaxBytes + UploadLimits.BytesPerMb)]
    [RequestFormLimits(MultipartBodyLengthLimit = UploadLimits.MediaMaxBytes + UploadLimits.BytesPerMb)]
    [ProducesResponseType(typeof(ApiResponse<MediaDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UploadMedia(
        IFormFile file,
        [FromForm] MediaType mediaType = MediaType.General,
        CancellationToken cancellationToken = default)
    {
        if (file == null || file.Length == 0)
        {
            throw new BadRequestException("No file was uploaded or file is empty.");
        }

        await using var stream = file.OpenReadStream();

        var command = new UploadMediaCommand(
            Stream: stream,
            OriginalFileName: file.FileName,
            DeclaredContentType: file.ContentType,
            FileSize: file.Length,
            MediaType: mediaType
        );

        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<MediaDto>.SuccessResult(result, "Media uploaded successfully."));
    }

    /// <summary>
    /// Get fresh Presigned Download URL for a media file (15-minute validity after ownership check).
    /// </summary>
    [Authorize]
    [HttpGet("{id}/download-url")]
    [ProducesResponseType(typeof(ApiResponse<MediaDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetDownloadUrl(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        return await HandleGetMediaUrl(id, cancellationToken);
    }

    /// <summary>
    /// Soft delete media record in database and delete physical object from object storage.
    /// </summary>
    [Authorize]
    [HttpDelete("{id}")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteMedia(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var command = new DeleteMediaCommand(
            MediaId: id
        );

        var result = await _sender.Send(command, cancellationToken);
        return Ok(ApiResponse<bool>.SuccessResult(result, "Media deleted successfully."));
    }

    private async Task<IActionResult> HandleGetMediaUrl(Guid id, CancellationToken cancellationToken)
    {
        var query = new GetMediaUrlQuery(
            MediaId: id
        );

        var result = await _sender.Send(query, cancellationToken);
        return Ok(ApiResponse<MediaDto>.SuccessResult(result, "Media access URL retrieved successfully."));
    }
}
