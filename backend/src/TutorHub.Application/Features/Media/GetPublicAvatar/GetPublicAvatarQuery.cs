using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Files;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Media.GetPublicAvatar;

public record GetPublicAvatarQuery(Guid MediaId) : IRequest<string>;

public class GetPublicAvatarQueryHandler(
    IAppDbContext context,
    IObjectStorageService storage,
    IOptions<MediaUrlOptions>? mediaUrlOptions = null)
    : IRequestHandler<GetPublicAvatarQuery, string>
{
    private readonly MediaUrlOptions _urlOptions = mediaUrlOptions?.Value ?? new MediaUrlOptions();

    public async Task<string> Handle(GetPublicAvatarQuery request, CancellationToken cancellationToken)
    {
        var media = await context.Media.AsNoTracking().FirstOrDefaultAsync(m =>
            m.Id == request.MediaId && m.MediaType == MediaType.Avatar &&
            !m.IsPrivate && m.Status == MediaStatus.Active, cancellationToken);
        if (media is null) throw new NotFoundException("Avatar", request.MediaId);
        return await storage.GenerateDownloadUrlAsync(media.ObjectKey, _urlOptions.DefaultExpiration, cancellationToken);
    }
}
