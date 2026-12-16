using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Files;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Media.GetPublicDemoVideo;

public record GetPublicDemoVideoQuery(Guid MediaId) : IRequest<string>;

/// <summary>
/// Public playback URL for a service demo video. Only publicly playable
/// <see cref="MediaType.ServiceDemoVideo"/> records resolve; every other media
/// type stays behind the authenticated download endpoint.
/// </summary>
public class GetPublicDemoVideoQueryHandler(
    IAppDbContext context,
    IObjectStorageService storage,
    IOptions<MediaUrlOptions>? mediaUrlOptions = null)
    : IRequestHandler<GetPublicDemoVideoQuery, string>
{
    private readonly MediaUrlOptions _urlOptions = mediaUrlOptions?.Value ?? new MediaUrlOptions();

    public async Task<string> Handle(GetPublicDemoVideoQuery request, CancellationToken cancellationToken)
    {
        var media = await context.Media
            .AsNoTracking()
            .FirstOrDefaultAsync(
                m => m.Id == request.MediaId &&
                     m.MediaType == MediaType.ServiceDemoVideo &&
                     !m.IsPrivate &&
                     m.Status == MediaStatus.Active,
                cancellationToken);

        if (media == null || media.ContentType != "video/mp4")
        {
            throw new NotFoundException("Service demo video", request.MediaId);
        }

        return await storage.GenerateDownloadUrlAsync(media.ObjectKey, _urlOptions.VideoExpiration, cancellationToken);
    }
}
