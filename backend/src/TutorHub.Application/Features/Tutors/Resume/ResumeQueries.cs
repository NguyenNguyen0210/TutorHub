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

public sealed class ResumeQueries(IAppDbContext db, ICurrentUserService current) :
    IRequestHandler<GetResumeQuery, ResumeDto>, IRequestHandler<GetPendingQualificationsQuery, List<QualificationDto>>
{
    public async Task<ResumeDto> Handle(GetResumeQuery request, CancellationToken ct)
    {
        var id = await ResumeAccess.ProfileAsync(db, current, ct);
        var degrees = await db.TutorEducations.AsNoTracking().Where(x => x.TutorProfileId == id).ToListAsync(ct);
        var certs = await db.TutorCertifications.AsNoTracking().Where(x => x.TutorProfileId == id).ToListAsync(ct);
        var jobs = await db.TutorExperiences.AsNoTracking().Where(x => x.TutorProfileId == id)
            .OrderByDescending(x => x.StartDate).ToListAsync(ct);
        return new(degrees.Cast<TutorQualification>().Concat(certs)
            .Where(x => x.Status != CredentialStatus.Superseded)
            .OrderByDescending(x => x.SubmittedAt).Select(x => QualificationDto.From(x)).ToList(),
            jobs.Select(ExperienceDto.From).ToList());
    }

    public async Task<List<QualificationDto>> Handle(GetPendingQualificationsQuery request, CancellationToken ct)
    {
        ResumeAccess.Admin(current);
        var degrees = await Pending(db.TutorEducations, ct);
        var certs = await Pending(db.TutorCertifications, ct);
        return degrees.Concat(certs).OrderBy(x => x.SubmittedAt).Take(100).ToList();
    }

    private static async Task<List<QualificationDto>> Pending<T>(DbSet<T> set, CancellationToken ct)
        where T : TutorQualification
    {
        var rows = await set.AsNoTracking().Where(x => x.Status == CredentialStatus.Pending)
            .OrderBy(x => x.SubmittedAt).ThenBy(x => x.Id).Take(100)
            .Select(x => new { Item = x, x.TutorProfile.User.FullName }).ToListAsync(ct);
        return rows.Select(x => QualificationDto.From(x.Item, x.FullName)).ToList();
    }
}
