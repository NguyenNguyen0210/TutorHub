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

public class UploadDisputeEvidenceCommandHandler : IRequestHandler<UploadDisputeEvidenceCommand, DisputeEvidenceDto>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly ICurrentUserService _currentUserService;
    private readonly IObjectStorageService _storage;
    private readonly ILogger<UploadDisputeEvidenceCommandHandler> _logger;

    public UploadDisputeEvidenceCommandHandler(
        IAppDbContext context,
        IClock clock,
        ICurrentUserService currentUserService,
        IObjectStorageService storage,
        ILogger<UploadDisputeEvidenceCommandHandler> logger)
    {
        _context = context;
        _clock = clock;
        _storage = storage;
        _logger = logger;
        _currentUserService = currentUserService;
    }

    public async Task<DisputeEvidenceDto> Handle(UploadDisputeEvidenceCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var dispute = await _context.Disputes
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == request.DisputeId, cancellationToken)
            ?? throw new NotFoundException(nameof(Dispute), request.DisputeId);

        var user = await _context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException(nameof(User), userId);

        var isAdmin = user.Role == UserRole.Admin;
        EnsureCanUpload(dispute, userId, isAdmin);

        if (dispute.Status is DisputeStatus.Resolved or DisputeStatus.Dismissed)
        {
            throw new BadRequestException("Cannot upload evidence for a closed dispute.");
        }

        await EnsureResponseOwnershipAsync(request.ResponseId, dispute.Id, userId, cancellationToken);

        var currentCount = await _context.DisputeEvidences
            .AsNoTracking()
            .CountAsync(e => e.DisputeId == dispute.Id && e.UploadedByUserId == userId, cancellationToken);
        if (currentCount >= UploadLimits.MaxEvidenceFilesPerUserPerDispute)
        {
            throw new BadRequestException(
                $"You can upload at most {UploadLimits.MaxEvidenceFilesPerUserPerDispute} evidence files per dispute.");
        }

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
            var stored = await _storage.UploadAsync(request.Content, key, mime, cancellationToken);
            if (stored.ObjectKey != key || stored.Size != request.FileSizeBytes)
            {
                throw new InvalidOperationException("Storage returned inconsistent evidence metadata.");
            }

            var latestStatus = await _context.Disputes
                .AsNoTracking()
                .Where(d => d.Id == dispute.Id)
                .Select(d => (DisputeStatus?)d.Status)
                .FirstOrDefaultAsync(cancellationToken);
            if (latestStatus is null or DisputeStatus.Resolved or DisputeStatus.Dismissed)
            {
                throw new ConflictException("Dispute was closed while evidence was uploading.");
            }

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
                CreatedAt = _clock.UtcNow
            };
            _context.DisputeEvidences.Add(evidence);
            await _context.SaveChangesAsync(cancellationToken);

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
            await TryDeleteUploadedAsync(key);
            throw;
        }
    }

    private async Task TryDeleteUploadedAsync(string key)
    {
        try
        {
            await _storage.DeleteAsync(key, CancellationToken.None);
        }
        catch (Exception cleanupError)
        {
            _logger.LogError(cleanupError, "Failed to clean up uncommitted dispute evidence {ObjectKey}", key);
        }
    }

    private static void EnsureCanUpload(Dispute dispute, Guid userId, bool isAdmin)
    {
        var isParticipant = dispute.InitiatorUserId == userId || dispute.RespondentUserId == userId;
        if (!isParticipant && !isAdmin)
        {
            throw new ForbiddenException("You do not have permission to upload evidence for this dispute.");
        }
    }

    private async Task EnsureResponseOwnershipAsync(Guid? responseId, Guid disputeId, Guid userId, CancellationToken cancellationToken)
    {
        if (!responseId.HasValue)
        {
            return;
        }

        var response = await _context.DisputeResponses
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == responseId.Value, cancellationToken);
        if (response == null || response.DisputeId != disputeId || response.AuthorUserId != userId)
        {
            throw new ForbiddenException("Evidence must belong to your own response in this dispute.");
        }
    }
}
