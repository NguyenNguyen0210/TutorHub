using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Features.Disputes.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Disputes.SubmitDisputeResponse;

public class SubmitDisputeResponseCommandHandler(
    IAppDbContext context,
    ICurrentUserService currentUser,
    IClock clock)
    : IRequestHandler<SubmitDisputeResponseCommand, DisputeResponseDto>
{
    public async Task<DisputeResponseDto> Handle(SubmitDisputeResponseCommand request, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserIdOrThrow();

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

            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.DisputeResponsesPrimaryKey))
            {
                var existing = await context.DisputeResponses
                    .AsNoTracking()
                    .FirstOrDefaultAsync(x => x.Id == request.SubmissionId, cancellationToken);
                if (existing is null || existing.DisputeId != dispute.Id || existing.AuthorUserId != userId || existing.Content != content)
                {
                    throw new ConflictException("Mã gửi giải trình đã được sử dụng cho nội dung khác.");
                }

                response = existing;
            }
        }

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
}
