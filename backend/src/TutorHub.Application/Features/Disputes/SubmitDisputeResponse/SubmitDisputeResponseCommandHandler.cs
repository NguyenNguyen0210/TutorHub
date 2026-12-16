using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Disputes.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Disputes.SubmitDisputeResponse;

public class SubmitDisputeResponseCommandHandler(
    IAppDbContext context,
    ICurrentUserService currentUser,
    IClock clock,
    ITransactionLock transactionLock)
    : IRequestHandler<SubmitDisputeResponseCommand, DisputeResponseDto>
{
    private readonly ITransactionLock _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));

    public async Task<DisputeResponseDto> Handle(SubmitDisputeResponseCommand request, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserIdOrThrow();
        await using var tx = await _transactionLock.BeginTransactionAsync(context, cancellationToken);
        try
        {
            // Serialize with admin resolution; no statement can be added after closure.
            await _transactionLock.LockRowAsync(
                context,
                $"SELECT 1 FROM \"Disputes\" WHERE \"Id\" = {request.DisputeId} FOR UPDATE",
                cancellationToken);

            var dispute = await context.Disputes.FirstOrDefaultAsync(x => x.Id == request.DisputeId, cancellationToken)
                ?? throw new NotFoundException(nameof(Dispute), request.DisputeId);
            if (userId != dispute.InitiatorUserId && userId != dispute.RespondentUserId)
                throw new ForbiddenException("Bạn không có quyền gửi giải trình cho khiếu nại này.");

            var author = await context.Users.AsNoTracking().FirstAsync(x => x.Id == userId, cancellationToken);
            var content = request.Content.Trim();
            var response = await context.DisputeResponses.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.SubmissionId, cancellationToken);
            if (response != null)
            {
                if (response.DisputeId != dispute.Id || response.AuthorUserId != userId || response.Content != content)
                    throw new ConflictException("Mã gửi giải trình đã được sử dụng cho nội dung khác.");
            }
            else
            {
                if (dispute.Status is DisputeStatus.Resolved or DisputeStatus.Dismissed)
                    throw new ConflictException("Khiếu nại đã kết thúc và không nhận thêm giải trình.");

                response = new DisputeResponse
                {
                    Id = request.SubmissionId,
                    DisputeId = dispute.Id,
                    AuthorUserId = userId,
                    Content = content,
                    CreatedAt = clock.UtcNow
                };
                context.DisputeResponses.Add(response);
                await context.SaveChangesAsync(cancellationToken);
            }

            if (tx is not null) await tx.CommitAsync(cancellationToken);
            return new DisputeResponseDto
            {
                Id = response.Id,
                DisputeId = response.DisputeId,
                AuthorUserId = userId,
                AuthorName = author.FullName,
                AuthorRole = author.Role,
                Content = response.Content,
                CreatedAt = response.CreatedAt
            };
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.DisputeResponsesPrimaryKey))
        {
            if (tx is not null) await tx.RollbackAsync(CancellationToken.None);
            throw new ConflictException("Mã gửi giải trình đã được sử dụng cho nội dung khác.");
        }
        catch
        {
            if (tx is not null) await tx.RollbackAsync(CancellationToken.None);
            throw;
        }
    }
}
