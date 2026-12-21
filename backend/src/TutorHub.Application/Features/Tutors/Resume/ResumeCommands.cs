using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Tutors.Resume;

public sealed class ResumeCommands(IAppDbContext db, ICurrentUserService current, IClock clock) :
    IRequestHandler<SubmitEducationCommand, Guid>, IRequestHandler<SubmitCertificationCommand, Guid>,
    IRequestHandler<ReviewQualificationCommand, Guid>, IRequestHandler<RemoveQualificationCommand, Guid>,
    IRequestHandler<SaveExperienceCommand, Guid>, IRequestHandler<DeleteExperienceCommand, Guid>
{
    public async Task<Guid> Handle(SubmitEducationCommand request, CancellationToken ct)
    {
        var id = await ResumeAccess.ProfileAsync(db, current, ct);
        var x = request.Input;
        var year = clock.UtcNow.Year;
        if (x.StudyStatus is not { } study || !Enum.IsDefined(study) || x.StartYear < 1900 || x.StartYear > year ||
            (study == StudyStatus.Studying ? x.EndYear != null : x.EndYear == null || x.EndYear < x.StartYear || x.EndYear > year))
            throw new BadRequestException("Invalid study period or study status.");
        return await Submit(db.TutorEducations, new TutorEducation
        {
            TutorProfileId = id, Institution = x.Institution.Trim(), Major = x.Major.Trim(),
            DegreeLevel = x.DegreeLevel.Trim(), Title = $"{x.DegreeLevel.Trim()} · {x.Major.Trim()}",
            StudyStatus = study, StartYear = x.StartYear, EndYear = x.EndYear,
            EvidenceMediaId = x.EvidenceMediaId, ReplacesId = x.ReplacesId, SubmittedAt = clock.UtcNow
        }, ct);
    }

    public async Task<Guid> Handle(SubmitCertificationCommand request, CancellationToken ct)
    {
        var id = await ResumeAccess.ProfileAsync(db, current, ct);
        var x = request.Input;
        var today = DateOnly.FromDateTime(clock.UtcNow);
        if (x.IssuedAt == default || x.IssuedAt > today || x.ExpiresAt < today)
            throw new BadRequestException("Invalid issue date or expired certificate.");
        return await Submit(db.TutorCertifications, new TutorCertification
        {
            TutorProfileId = id, Title = x.Title.Trim(), Institution = x.Institution.Trim(), Score = x.Score?.Trim(),
            IssuedAt = x.IssuedAt, ExpiresAt = x.ExpiresAt, EvidenceMediaId = x.EvidenceMediaId,
            ReplacesId = x.ReplacesId, SubmittedAt = clock.UtcNow
        }, ct);
    }

    private async Task<Guid> Submit<T>(DbSet<T> set, T item, CancellationToken ct) where T : TutorQualification
    {
        if (item.ReplacesId is Guid old && !await set.AnyAsync(x => x.Id == old &&
            x.TutorProfileId == item.TutorProfileId && x.Status == CredentialStatus.Approved, ct))
            throw new NotFoundException("Qualification", old);
        await CheckEvidence(item, current.UserIdOrThrow(), ct);
        set.Add(item);
        return await Save(item.Id, ct);
    }

    private async Task CheckEvidence(TutorQualification item, Guid owner, CancellationToken ct)
    {
        if (!await db.Media.AnyAsync(m => m.Id == item.EvidenceMediaId && m.UploadedByUserId == owner
            && m.Status == MediaStatus.Active && m.IsPrivate && m.MediaType == MediaType.Certificate, ct))
            throw new BadRequestException("A private supporting document owned by this tutor is required.");
    }

    private async Task<TutorQualification> Find(string kind, Guid id, CancellationToken ct)
    {
        TutorQualification? item = kind switch
        {
            "educations" => await db.TutorEducations.SingleOrDefaultAsync(x => x.Id == id, ct),
            "certifications" => await db.TutorCertifications.SingleOrDefaultAsync(x => x.Id == id, ct),
            _ => null
        };
        return item ?? throw new NotFoundException("Qualification", id);
    }

    public async Task<Guid> Handle(ReviewQualificationCommand request, CancellationToken ct)
    {
        var admin = ResumeAccess.Admin(current);
        if (request.Input.Approve is not bool approve || (!approve && string.IsNullOrWhiteSpace(request.Input.Reason)))
            throw new BadRequestException("A decision and a reason for rejection are required.");
        var item = await Find(request.Kind, request.Id, ct);
        if (item.Status != CredentialStatus.Pending) throw new ConflictException("Already reviewed.");
        var owner = await db.TutorProfiles.Where(x => x.Id == item.TutorProfileId).Select(x => x.UserId).SingleAsync(ct);
        if (owner == admin) throw new ForbiddenException("Cannot review your own submission.");
        if (approve)
        {
            await CheckEvidence(item, owner, ct);
            if (item is TutorCertification c && c.ExpiresAt < DateOnly.FromDateTime(clock.UtcNow))
                throw new ConflictException("The certificate has expired.");
            if (item.ReplacesId is Guid previous)
            {
                var old = await Find(request.Kind, previous, ct);
                if (old.TutorProfileId != item.TutorProfileId || old.Status != CredentialStatus.Approved)
                    throw new ConflictException("The original qualification is no longer current.");
                old.Supersede();
            }
        }
        item.Review(admin, clock.UtcNow, approve, request.Input.Reason);
        return await Save(item.Id, ct);
    }

    public async Task<Guid> Handle(RemoveQualificationCommand request, CancellationToken ct)
    {
        var profile = await ResumeAccess.ProfileAsync(db, current, ct);
        var item = await Find(request.Kind, request.Id, ct);
        if (item.TutorProfileId != profile) throw new NotFoundException("Qualification", request.Id);
        if (item.Status == CredentialStatus.Pending)
        {
            if (item is TutorEducation e) db.TutorEducations.Remove(e);
            else db.TutorCertifications.Remove((TutorCertification)item);
        }
        else if (item.Status == CredentialStatus.Approved)
        {
            var pending = item is TutorEducation
                ? await db.TutorEducations.AnyAsync(x => x.ReplacesId == item.Id && x.Status == CredentialStatus.Pending, ct)
                : await db.TutorCertifications.AnyAsync(x => x.ReplacesId == item.Id && x.Status == CredentialStatus.Pending, ct);
            if (pending) throw new ConflictException("Withdraw the pending revision first.");
            item.Supersede();
        }
        else throw new ConflictException("Only pending or published items can be withdrawn.");
        return await Save(item.Id, ct);
    }

    public async Task<Guid> Handle(SaveExperienceCommand request, CancellationToken ct)
    {
        var profile = await ResumeAccess.ProfileAsync(db, current, ct);
        var x = request.Input;
        var today = DateOnly.FromDateTime(clock.UtcNow);
        if (x.StartDate == default || x.StartDate > today || x.EndDate < x.StartDate || x.EndDate > today)
            throw new BadRequestException("Invalid employment dates.");
        var job = request.Id is Guid id ? await Experience(profile, id, ct) : new TutorExperience { TutorProfileId = profile };
        job.Organization = x.Organization.Trim();
        job.Position = x.Position.Trim();
        job.StartDate = x.StartDate;
        job.EndDate = x.EndDate;
        job.Description = x.Description?.Trim();
        if (request.Id == null) db.TutorExperiences.Add(job);
        return await Save(job.Id, ct);
    }

    public async Task<Guid> Handle(DeleteExperienceCommand request, CancellationToken ct)
    {
        var profile = await ResumeAccess.ProfileAsync(db, current, ct);
        db.TutorExperiences.Remove(await Experience(profile, request.Id, ct));
        return await Save(request.Id, ct);
    }

    private async Task<TutorExperience> Experience(Guid profile, Guid id, CancellationToken ct) =>
        await db.TutorExperiences.SingleOrDefaultAsync(x => x.Id == id && x.TutorProfileId == profile, ct)
        ?? throw new NotFoundException("Experience", id);

    private async Task<Guid> Save(Guid id, CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("The record has changed. Reload before continuing."); }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation()) { throw new ConflictException("A revision is already pending."); }
        return id;
    }
}
