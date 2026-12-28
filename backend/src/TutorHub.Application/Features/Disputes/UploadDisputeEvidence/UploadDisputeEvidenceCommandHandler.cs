using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Files;
using TutorHub.Application.Common.Security;
using TutorHub.Application.Features.Disputes.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Disputes.UploadDisputeEvidence;

public class UploadDisputeEvidenceCommandHandler(
    IAppDbContext context,
    IClock clock,
    ICurrentUserService currentUserService,
    IObjectStorageService storage,
    ILogger<UploadDisputeEvidenceCommandHandler> logger)
    : IRequestHandler<UploadDisputeEvidenceCommand, DisputeEvidenceDto>
{
    public async Task<DisputeEvidenceDto> Handle(UploadDisputeEvidenceCommand request, CancellationToken cancellationToken)
    {
        var userId = currentUserService.UserIdOrThrow();
        var isAdmin = currentUserService.Role == UserRole.Admin;

        var dispute = await context.Disputes
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == request.DisputeId, cancellationToken)
            ?? throw new NotFoundException(nameof(Dispute), request.DisputeId);

        if (!isAdmin && dispute.InitiatorUserId != userId && dispute.RespondentUserId != userId)
            throw new ForbiddenException("You do not have permission to upload evidence for this dispute.");

        if (dispute.Status is DisputeStatus.Resolved or DisputeStatus.Dismissed)
            throw new BadRequestException("Cannot upload evidence for a closed dispute.");

        if (request.ResponseId.HasValue)
        {
            var ownsResponse = await context.DisputeResponses
                .AsNoTracking()
                .AnyAsync(r => r.Id == request.ResponseId.Value && r.DisputeId == dispute.Id && r.AuthorUserId == userId, cancellationToken);
            if (!ownsResponse)
                throw new ForbiddenException("Evidence must belong to your own response in this dispute.");
        }

        var currentCount = await context.DisputeEvidences
            .AsNoTracking()
            .CountAsync(e => e.DisputeId == dispute.Id && e.UploadedByUserId == userId, cancellationToken);
        if (currentCount >= UploadLimits.MaxEvidenceFilesPerUserPerDispute)
            throw new BadRequestException($"You can upload at most {UploadLimits.MaxEvidenceFilesPerUserPerDispute} evidence files per dispute.");

        var ext = Path.GetExtension(request.FileName).ToLowerInvariant();
        if (request.Content == null || request.FileSizeBytes <= 0 || request.FileSizeBytes > UploadLimits.EvidenceMaxBytes
            || !request.Content.CanSeek || request.Content.Length != request.FileSizeBytes
            || !FileSignatureValidator.IsValidSignature(request.Content, ext, out var mime)
            || !UploadLimits.EvidenceMimeTypes.Contains(mime))
        {
            throw new BadRequestException("Invalid evidence file. Allowed formats: JPG, PNG, WEBP, PDF, TXT; maximum 10 MB.");
        }

        var key = $"reports/evidence/{dispute.Id:N}/{Guid.NewGuid():N}{ext}";
        try
        {
            request.Content.Position = 0;
            var stored = await storage.UploadAsync(request.Content, key, mime, cancellationToken);

            var isStillOpen = await context.Disputes
                .AsNoTracking()
                .AnyAsync(d => d.Id == dispute.Id && d.Status != DisputeStatus.Resolved && d.Status != DisputeStatus.Dismissed, cancellationToken);
            if (!isStillOpen)
                throw new ConflictException("Cannot upload evidence because the dispute was closed during upload.");

            var evidence = new DisputeEvidence
            {
                Id = Guid.NewGuid(),
                DisputeId = dispute.Id,
                ResponseId = request.ResponseId,
                UploadedByUserId = userId,
                FileName = Path.GetFileName(request.FileName),
                ObjectKey = key,
                FileUrl = string.Empty,
                ContentType = mime,
                FileSizeBytes = stored.Size,
                CreatedAt = clock.UtcNow
            };

            context.DisputeEvidences.Add(evidence);
            await context.SaveChangesAsync(cancellationToken);

            return new DisputeEvidenceDto
            {
                Id = evidence.Id,
                DisputeId = evidence.DisputeId,
                ResponseId = evidence.ResponseId,
                UploadedByUserId = userId,
                FileName = evidence.FileName,
                FileUrl = $"/api/v1/disputes/{evidence.DisputeId}/evidence/{evidence.Id}/download",
                ContentType = mime,
                FileSizeBytes = evidence.FileSizeBytes,
                CreatedAt = evidence.CreatedAt
            };
        }
        catch
        {
            try
            {
                await storage.DeleteAsync(key, CancellationToken.None);
            }
            catch (Exception cleanupError)
            {
                logger.LogError(cleanupError, "Failed to clean up uncommitted dispute evidence {ObjectKey}", key);
            }

            throw;
        }
    }
}
