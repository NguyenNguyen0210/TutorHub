using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Media.DeleteMedia;

public class DeleteMediaCommandHandler : IRequestHandler<DeleteMediaCommand, bool>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IObjectStorageService _storageService;
    private readonly ICurrentUserService _currentUserService;

    public DeleteMediaCommandHandler(
        IAppDbContext context,
        IClock clock,
        IObjectStorageService storageService,
        ICurrentUserService currentUserService)
    {
        _context = context;
        _clock = clock;
        _storageService = storageService;
        _currentUserService = currentUserService;
    }

    public async Task<bool> Handle(DeleteMediaCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();
        var role = _currentUserService.Role;

        var media = await _context.Media
            .FirstOrDefaultAsync(m => m.Id == request.MediaId, cancellationToken);

        if (media == null)
        {
            throw new NotFoundException("Media", request.MediaId);
        }

        // 1. Ownership Authorization Check
        var isOwner = media.UploadedByUserId == userId;
        var isAdmin = role == UserRole.Admin;

        if (!isOwner && !isAdmin)
        {
            throw new ForbiddenException("You do not have permission to delete this media file.");
        }

        // 2. Soft-delete in Database (only check active references on initial delete;
        // an already-tombstoned record remains retryable when object storage deletion previously failed).
        if (media.Status != MediaStatus.Deleted)
        {
            await EnsureNotReferencedAsync(media, cancellationToken);

            media.Status = MediaStatus.Deleted;
            media.DeletedAt = _clock.UtcNow;
            await _context.SaveChangesAsync(cancellationToken);
        }

        // 3. Delete physical object in object storage (idempotent for already missing objects).
        await _storageService.DeleteAsync(media.ObjectKey, cancellationToken);

        return true;
    }

    private async Task EnsureNotReferencedAsync(Domain.Entities.Media media, CancellationToken cancellationToken)
    {
        var idToken = media.Id.ToString("D");

        switch (media.MediaType)
        {
            case MediaType.Avatar:
            {
                var fragment = $"/media/{idToken}/avatar";
                var inUse = await _context.Users.AsNoTracking()
                    .AnyAsync(u => u.AvatarUrl != null && u.AvatarUrl.ToLower().Contains(fragment), cancellationToken);
                if (inUse)
                {
                    throw new ConflictException("Cannot delete an avatar that is currently in use. Change or remove your avatar first.");
                }
                break;
            }

            case MediaType.ServiceCover:
            {
                var fragment = $"/media/{idToken}/cover";
                var inUse = await _context.Services.AsNoTracking()
                    .AnyAsync(s => s.CoverImageUrl != null && s.CoverImageUrl.ToLower().Contains(fragment), cancellationToken);
                if (inUse)
                {
                    throw new ConflictException("Cannot delete a service cover that is currently in use. Change or remove it from the service first.");
                }
                break;
            }

            case MediaType.ServiceDemoVideo:
            {
                var fragment = $"/media/{idToken}/demo-video";
                var inUse = await _context.Services.AsNoTracking()
                    .AnyAsync(s => s.TrialVideoUrl != null && s.TrialVideoUrl.ToLower().Contains(fragment), cancellationToken);
                if (inUse)
                {
                    throw new ConflictException("Cannot delete a demo video that is currently in use. Remove or replace it on the service first.");
                }
                break;
            }

            case MediaType.Certificate:
            {
                if (await _context.TutorEducations.AnyAsync(e => e.EvidenceMediaId == media.Id, cancellationToken)
                    || await _context.TutorCertifications.AnyAsync(c => c.EvidenceMediaId == media.Id, cancellationToken))
                    throw new ConflictException("This document is part of a tutor review.");
                var candidateDocs = await _context.TutorApplications.AsNoTracking()
                    .Where(a => (a.Status == TutorApplicationStatus.Pending || a.Status == TutorApplicationStatus.Approved)
                                && a.DocumentsJson != null
                                && a.DocumentsJson.ToLower().Contains(idToken))
                    .Select(a => a.DocumentsJson!)
                    .ToListAsync(cancellationToken);

                if (candidateDocs.Any(json => DocumentsJsonReferencesMedia(json, media.Id)))
                {
                    throw new ConflictException("Cannot delete a certificate attached to a pending or approved tutor application.");
                }
                break;
            }
        }
    }

    private static bool DocumentsJsonReferencesMedia(string json, Guid mediaId)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (TryGetGuidProperty(item, "mediaId", out var parsedMediaId) && parsedMediaId == mediaId)
                {
                    return true;
                }

                if (TryGetGuidProperty(item, "id", out var parsedId) && parsedId == mediaId)
                {
                    return true;
                }
            }

            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryGetGuidProperty(JsonElement element, string propertyName, out Guid value)
    {
        if (element.TryGetProperty(propertyName, out var prop) &&
            prop.ValueKind == JsonValueKind.String &&
            Guid.TryParse(prop.GetString(), out value))
        {
            return true;
        }

        value = Guid.Empty;
        return false;
    }
}
