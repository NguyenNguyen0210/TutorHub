using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Tutors.Resume;

internal static class ResumeAccess
{
    public static async Task<Guid> ProfileAsync(IAppDbContext db, ICurrentUserService current, CancellationToken ct)
    {
        var userId = current.UserIdOrThrow();
        if (current.Role != UserRole.Tutor) throw new ForbiddenException("Tutor access required.");
        var id = await db.TutorProfiles.Where(t => t.UserId == userId &&
                t.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved))
            .Select(t => (Guid?)t.Id).SingleOrDefaultAsync(ct);
        return id ?? throw new ForbiddenException("Approved tutor profile required.");
    }

    public static Guid Admin(ICurrentUserService current) =>
        current.Role == UserRole.Admin ? current.UserIdOrThrow() : throw new ForbiddenException("Admin access required.");
}
