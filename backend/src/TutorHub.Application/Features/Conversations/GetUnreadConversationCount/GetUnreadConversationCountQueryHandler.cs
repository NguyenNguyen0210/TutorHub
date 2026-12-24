using MediatR;
using Microsoft.EntityFrameworkCore;

namespace TutorHub.Application.Features.Conversations.GetUnreadConversationCount;

public sealed class GetUnreadConversationCountQueryHandler(
    IAppDbContext dbContext,
    ICurrentUserService currentUserService) : IRequestHandler<GetUnreadConversationCountQuery, int>
{
    public async Task<int> Handle(GetUnreadConversationCountQuery request, CancellationToken cancellationToken)
    {
        if (!currentUserService.IsAuthenticated || !currentUserService.UserId.HasValue)
        {
            throw new UnauthorizedException("User is not authenticated.");
        }

        var currentUserId = currentUserService.UserId.Value;

        // Resolve profile IDs in one PK lookup so PostgreSQL scopes Conversations via IX_Conversations_Student/Tutor
        // and checks unread existence via the partial index IX_Messages_Unread.
        var profiles = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == currentUserId)
            .Select(u => new
            {
                StudentProfileId = u.StudentProfile != null ? (Guid?)u.StudentProfile.Id : null,
                TutorProfileId = u.TutorProfile != null ? (Guid?)u.TutorProfile.Id : null
            })
            .FirstOrDefaultAsync(cancellationToken);

        var studentProfileId = profiles?.StudentProfileId;
        var tutorProfileId = profiles?.TutorProfileId;
        if (!studentProfileId.HasValue && !tutorProfileId.HasValue)
        {
            return 0;
        }

        var baseQuery = dbContext.Conversations.AsNoTracking();
        if (studentProfileId.HasValue && tutorProfileId.HasValue)
        {
            var sId = studentProfileId.Value;
            var tId = tutorProfileId.Value;
            baseQuery = baseQuery.Where(c => c.StudentProfileId == sId || c.TutorProfileId == tId);
        }
        else if (studentProfileId.HasValue)
        {
            var sId = studentProfileId.Value;
            baseQuery = baseQuery.Where(c => c.StudentProfileId == sId);
        }
        else
        {
            var tId = tutorProfileId!.Value;
            baseQuery = baseQuery.Where(c => c.TutorProfileId == tId);
        }

        return await baseQuery.CountAsync(
            c => dbContext.Messages.Any(m =>
                m.ConversationId == c.Id && m.SenderUserId != currentUserId && !m.IsRead),
            cancellationToken);
    }
}
