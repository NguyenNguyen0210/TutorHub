using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using System.Text;
using TutorHub.Application.Features.Tutors.Resume;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.TutorApplications.ApproveTutorApplication;
using TutorHub.Application.Features.TutorApplications.RejectTutorApplication;
using TutorHub.Application.Features.TutorApplications.GetAdminTutorApplications;
using TutorHub.Application.Features.Media.UploadMedia;
using TutorHub.Application.Features.Tutors.GetTutorById;
using TutorHub.Application.Features.TutorApplications.ResubmitTutorApplication;
using TutorHub.Application.Features.TutorApplications.SubmitTutorApplication;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class TutorApplicationQualificationsTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task AdminReviewList_ExposesRecordedReviewerAndPreventsReReviewOfApprovedApplication()
    {
        var (applicant, admin) = await CreateApplicant();
        var submitted = await SendAsync(new SubmitTutorApplicationCommand("Applicant introduction", "Submitted education", 2));
        SetCurrentUser(admin.Id, UserRole.Admin);
        var before = await SendAsync(new GetAdminTutorApplicationsQuery(Search: applicant.Email));
        var pending = before.Items.Single(a => a.Id == submitted.Id);
        pending.ReviewedAt.Should().BeNull();
        pending.ReviewedByAdminName.Should().BeNull();

        await SendAsync(new ApproveTutorApplicationCommand(submitted.Id));
        var after = await SendAsync(new GetAdminTutorApplicationsQuery(Search: applicant.Email));
        var approved = after.Items.Single(a => a.Id == submitted.Id);
        approved.Status.Should().Be("Approved");
        approved.ReviewedAt.Should().NotBeNull();
        approved.ReviewedByAdminName.Should().Be(admin.FullName);

        var approveAgain = () => SendAsync(new ApproveTutorApplicationCommand(submitted.Id));
        await approveAgain.Should().ThrowAsync<InvalidOperationException>();
        var rejectApproved = () => SendAsync(new RejectTutorApplicationCommand(submitted.Id, "Cannot reject an approved application"));
        await rejectApproved.Should().ThrowAsync<InvalidOperationException>();
        (await Db.TutorProfiles.CountAsync(p => p.UserId == applicant.Id)).Should().Be(1);
    }

    [Fact]
    public async Task TutorCanPublishWorkButOnlyAdminCanPublishAndReplaceQualifications()
    {
        var (tutor, admin) = await CreateApplicant();
        var application = await SendAsync(new SubmitTutorApplicationCommand("Teaching mathematics", "Student at FTU", 1));
        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new ApproveTutorApplicationCommand(application.Id));
        SetCurrentUser(tutor.Id, UserRole.Tutor);
        var profile = await Db.TutorProfiles.SingleAsync(t => t.UserId == tutor.Id);
        var old = (await SendAsync(new GetResumeQuery())).Qualifications.Single();
        using var file = new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n%%EOF"));
        var proof = await SendAsync(new UploadMediaCommand(file, "proof.pdf", "application/pdf", file.Length, MediaType.Certificate));
        var degree = await SendAsync(new SubmitEducationCommand(new("FTU", "Bachelor", "Finance",
            StudyStatus.Graduated, 2018, 2022, proof.Id, old.Id)));
        var cert = await SendAsync(new SubmitCertificationCommand(new("IELTS", "IELTS", new DateOnly(2024, 1, 1), null, proof.Id, "8.5")));
        var job = await SendAsync(new SaveExperienceCommand(null, new("Centre", "Instructor", new DateOnly(2021, 1, 1), null)));
        var detail = await SendAsync(new GetTutorByIdQuery(profile.Id));
        detail.Experiences!.Single().Id.Should().Be(job);
        detail.Credentials!.Single().Title.Should().Be("Student at FTU");
        var approve = new ReviewQualificationCommand("educations", degree, new(true));
        await Assert.ThrowsAsync<ForbiddenException>(() => SendAsync(approve));
        SetCurrentUser(admin.Id, UserRole.Admin);
        (await SendAsync(new GetPendingQualificationsQuery())).Should().Contain(x => x.Id == degree);
        await SendAsync(approve);
        await Assert.ThrowsAsync<ConflictException>(() => SendAsync(approve));
        await Assert.ThrowsAsync<BadRequestException>(() => SendAsync(new ReviewQualificationCommand("certifications", cert, new(false))));
        await SendAsync(new ReviewQualificationCommand("certifications", cert, new(false, "Unreadable")));
        SetCurrentUser(tutor.Id, UserRole.Tutor);
        (await SendAsync(new GetResumeQuery())).Qualifications.Single(x => x.Id == cert).RejectionReason.Should().Be("Unreadable");
        await SendAsync(new DeleteExperienceCommand(job));
        SetCurrentUser(null, null, false);
        detail = await SendAsync(new GetTutorByIdQuery(profile.Id));
        detail.Experiences.Should().BeEmpty();
        detail.Credentials!.Single().StudyStatus.Should().Be("Graduated");
        detail.IsVerified.Should().BeTrue();
    }

    [Fact]
    public async Task ResumeEndpointsRequireOwnerAndKeepExperienceSeparateFromReviews()
    {
        var (tutor, admin) = await CreateApplicant();
        var submitted = await SendAsync(new SubmitTutorApplicationCommand("My introduction", "Degree", 2));
        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new ApproveTutorApplicationCommand(submitted.Id));
        SetCurrentUser(tutor.Id, UserRole.Tutor);
        using var client = Factory.CreateClient();
        var token = Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(tutor);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        const string path = "/api/v1/tutors/me/experiences";
        var job = new ExperienceInput("Centre", "Instructor", new DateOnly(2022, 1, 1), null);
        var result = await client.PostAsJsonAsync(path, job);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, job with { Position = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/admin/tutor-qualifications")).StatusCode);
        var id = (await SendAsync(new GetResumeQuery())).Experiences.Single().Id;
        var (other, _) = await CreateApplicant();
        var next = await SendAsync(new SubmitTutorApplicationCommand("Other introduction", "Degree", 2));
        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new ApproveTutorApplicationCommand(next.Id));
        SetCurrentUser(other.Id, UserRole.Tutor);
        await Assert.ThrowsAsync<NotFoundException>(() => SendAsync(new DeleteExperienceCommand(id)));
        await Assert.ThrowsAsync<NotFoundException>(() => SendAsync(new SaveExperienceCommand(id, job)));
    }

    [Fact]
    public async Task CertificationFilterExcludesBioPendingAndExpiredRows()
    {
        var (user, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var key = $"Exam{Guid.NewGuid():N}";
        tutor.Bio = key;
        tutor.Education = key;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var expired = new TutorCertification { TutorProfileId = tutor.Id, Title = key, ExpiresAt = today.AddDays(-1), SubmittedAt = DateTime.UtcNow };
        expired.Review(admin.Id, DateTime.UtcNow, true);
        var pending = new TutorCertification { TutorProfileId = tutor.Id, Title = key, SubmittedAt = DateTime.UtcNow };
        Db.TutorCertifications.AddRange(expired, pending);
        await Db.SaveChangesAsync();
        var query = new TutorHub.Application.Features.Tutors.GetTutors.GetTutorsQuery(Certification: key);
        (await SendAsync(query)).Items.Should().BeEmpty();
        pending.Review(admin.Id, DateTime.UtcNow, true);
        await Db.SaveChangesAsync();
        (await SendAsync(query)).Items.Single().Id.Should().Be(tutor.Id);
        var detail = await SendAsync(new GetTutorByIdQuery(tutor.Id));
        detail.Credentials!.Single().Id.Should().Be($"certificate-{pending.Id}");
    }

    private async Task<(User Applicant, User Admin)> CreateApplicant()
    {
        var (_, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var applicant = new User {
            Id = Guid.NewGuid(), Email = $"applicant.{Guid.NewGuid():N}@test.local",
            FullName = "Applicant", PasswordHash = SeedHelper.DemoPasswordHash,
            Role = UserRole.Tutor, Status = AccountStatus.Active, CreatedAt = DateTime.UtcNow
        };
        Db.Users.Add(applicant);
        await Db.SaveChangesAsync();
        SetCurrentUser(applicant.Id, UserRole.Tutor);
        return (applicant, admin);
    }

    [Fact]
    public async Task SubmittedQualificationsAndPrivateDocuments_AppearOnlyAfterApproval()
    {
        var (applicant, admin) = await CreateApplicant();
        using var pdf = new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n%%EOF"));
        var uploaded = await SendAsync(new UploadMediaCommand(pdf, "Degree.pdf", "application/pdf", pdf.Length, MediaType.Certificate));
        var submitted = await SendAsync(new SubmitTutorApplicationCommand(
            "Applicant introduction", "Bachelor of Physics", 2, University: "Submitted University",
            Major: "Physics", DegreeLevel: "Bachelor", Certifications: "Submitted certificate",
            Methodology: "Submitted teaching method", Achievements: "Submitted results",
            DocumentIds: new() { uploaded.Id }));
        var application = await Db.TutorApplications.AsNoTracking().SingleAsync(a => a.Id == submitted.Id);
        application.University.Should().Be("Submitted University");
        application.Certifications.Should().Be("Submitted certificate");
        using var documents = JsonDocument.Parse(application.DocumentsJson!);
        documents.RootElement[0].GetProperty("mediaId").GetGuid().Should().Be(uploaded.Id);
        application.DocumentsJson.Should().NotContain("storage.test");
        (await Db.TutorEducations.AnyAsync(e => e.TutorProfile.UserId == applicant.Id)).Should().BeFalse();
        (await Db.TutorCertifications.AnyAsync(c => c.TutorProfile.UserId == applicant.Id)).Should().BeFalse();
        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new ApproveTutorApplicationCommand(application.Id));
        var profileId = await Db.TutorProfiles.Where(t => t.UserId == applicant.Id).Select(t => t.Id).SingleAsync();
        SetCurrentUser(null, null, false);
        var profile = await SendAsync(new GetTutorByIdQuery(profileId));
        profile.Credentials.Should().HaveCount(2);
        profile.Credentials.Should().Contain(c => c.Title == "Submitted certificate");
        profile.Credentials.Should().OnlyContain(c => c.IsApproved && c.ReviewedAt.HasValue);
    }

    [Fact]
    public async Task Submission_CannotAttachAnotherUsersDocument()
    {
        var (_, _, otherAdmin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(otherAdmin.Id, UserRole.Admin);
        using var pdf = new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"));
        var other = await SendAsync(new UploadMediaCommand(pdf, "Other.pdf", "application/pdf", pdf.Length, MediaType.Certificate));
        await CreateApplicant();
        var submit = () => SendAsync(new SubmitTutorApplicationCommand(
            "Applicant introduction", "Bachelor of Physics", 2, DocumentIds: new() { other.Id }));
        await submit.Should().ThrowAsync<BadRequestException>();
    }

    [Fact]
    public async Task RejectedApplicationResubmission_UsesNewQualificationSnapshot()
    {
        var (applicant, admin) = await CreateApplicant();
        var first = await SendAsync(new SubmitTutorApplicationCommand("Applicant introduction", "Old education", 1));
        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new RejectTutorApplicationCommand(first.Id, "Please update qualifications"));
        SetCurrentUser(applicant.Id, UserRole.Tutor);
        var next = await SendAsync(new ResubmitTutorApplicationCommand(
            "Updated introduction", "Updated education", 2,
            University: "Updated University", Certifications: "Updated certificate", DocumentIds: new()));
        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new ApproveTutorApplicationCommand(next.Id));
        var profileId = await Db.TutorProfiles.Where(t => t.UserId == applicant.Id).Select(t => t.Id).SingleAsync();
        SetCurrentUser(null, null, false);
        var profile = await SendAsync(new GetTutorByIdQuery(profileId));
        profile.Credentials.Should().Contain(c => c.Title == "Updated certificate");
        profile.Credentials.Should().NotContain(c => c.Title == "Old education");
    }
}
