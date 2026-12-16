using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Files;
using TutorHub.Application.Common.Security;
using TutorHub.Application.Features.Disputes.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Disputes.UploadDisputeEvidence;

public class UploadDisputeEvidenceCommandHandler : IRequestHandler<UploadDisputeEvidenceCommand, DisputeEvidenceDto>
{
    private readonly ITransactionLock _transactionLock;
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
        ILogger<UploadDisputeEvidenceCommandHandler> logger,
        ITransactionLock transactionLock)
    {
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
        _context = context;
        _clock = clock;
        _storage = storage;
        _logger = logger;
        _currentUserService = currentUserService;
    }

    public async Task<DisputeEvidenceDto> Handle(UploadDisputeEvidenceCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        // Phase 1: Pre-upload validation outside any DB transaction (AsNoTracking so post-lock reload reads fresh state).
        var preCheckDispute = await _context.Disputes
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == request.DisputeId, cancellationToken)
            ?? throw new NotFoundException(nameof(Dispute), request.DisputeId);

        var user = await _context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException(nameof(User), userId);

        var isAdmin = user.Role == UserRole.Admin;
        EnsureCanUpload(preCheckDispute, userId, isAdmin);

        if (preCheckDispute.Status is DisputeStatus.Resolved or DisputeStatus.Dismissed)
        {
            throw new BadRequestException("Cannot upload evidence for a closed dispute.");
        }

        await EnsureResponseOwnershipAsync(request.ResponseId, preCheckDispute.Id, userId, cancellationToken);

        var currentCount = await _context.DisputeEvidences
            .AsNoTracking()
            .CountAsync(e => e.DisputeId == preCheckDispute.Id && e.UploadedByUserId == userId, cancellationToken);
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

        // Phase 2: Upload bytes to R2 completely outside any DB transaction / row lock.
        var key = $"reports/evidence/{preCheckDispute.Id:N}/{Guid.NewGuid():N}{ext}";
        var commitAttempted = false;
        try
        {
            request.Content.Position = 0;
            var stored = await _storage.UploadAsync(request.Content, key, mime, cancellationToken);
            if (stored.ObjectKey != key || stored.Size != request.FileSizeBytes)
            {
                throw new InvalidOperationException("Storage returned inconsistent evidence metadata.");
            }

            // Phase 3: Short DB transaction locking Dispute, re-verifying state/response/quota, and persisting metadata.
            DisputeEvidence evidence;
            await using (var transaction = await _transactionLock.BeginTransactionAsync(_context, cancellationToken))
            {
                try
                {
                    await _transactionLock.LockRowAsync(
                        _context,
                        $"SELECT 1 FROM \"Disputes\" WHERE \"Id\" = {request.DisputeId} FOR UPDATE",
                        cancellationToken);

                    var dispute = await _context.Disputes
                        .FirstOrDefaultAsync(d => d.Id == request.DisputeId, cancellationToken)
                        ?? throw new NotFoundException(nameof(Dispute), request.DisputeId);

                    EnsureCanUpload(dispute, userId, isAdmin);

                    if (dispute.Status is DisputeStatus.Resolved or DisputeStatus.Dismissed)
                    {
                        throw new ConflictException("Cannot upload evidence because the dispute was closed during upload.");
                    }

                    await EnsureResponseOwnershipAsync(request.ResponseId, dispute.Id, userId, cancellationToken);

                    var lockedCount = await _context.DisputeEvidences
                        .CountAsync(e => e.DisputeId == dispute.Id && e.UploadedByUserId == userId, cancellationToken);
                    if (lockedCount >= UploadLimits.MaxEvidenceFilesPerUserPerDispute)
                    {
                        throw new BadRequestException(
                            $"You can upload at most {UploadLimits.MaxEvidenceFilesPerUserPerDispute} evidence files per dispute.");
                    }

                    evidence = new DisputeEvidence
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

                    if (transaction != null)
                    {
                        commitAttempted = true;
                        await transaction.CommitAsync(cancellationToken);
                    }
                }
                catch
                {
                    // Roll back and release DB lock before exiting to R2 cleanup.
                    if (transaction != null && !commitAttempted)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                    }

                    throw;
                }
            }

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
            // A lost commit acknowledgement has an unknown outcome. Retain the
            // object for reconciliation rather than delete potentially committed evidence.
            if (commitAttempted)
            {
                _logger.LogError("Evidence commit outcome requires reconciliation for {ObjectKey}", key);
                throw;
            }

            // Cleanup runs after DB transaction rollback/disposal (no DB lock held).
            try
            {
                await _storage.DeleteAsync(key, CancellationToken.None);
            }
            catch (Exception cleanupError)
            {
                _logger.LogError(cleanupError, "Failed to clean up uncommitted dispute evidence {ObjectKey}", key);
            }

            throw;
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
