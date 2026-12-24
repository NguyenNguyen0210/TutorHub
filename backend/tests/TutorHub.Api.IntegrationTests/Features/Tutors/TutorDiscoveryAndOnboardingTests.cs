using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using System.Text;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Media.UploadMedia;
using TutorHub.Application.Features.Services.AdminForceUnpublishService;
using TutorHub.Application.Features.Services.GetPublicServices;
using TutorHub.Application.Features.Services.GetServiceDetail;
using TutorHub.Application.Features.TutorApplications.ApproveTutorApplication;
using TutorHub.Application.Features.TutorApplications.GetAdminTutorApplications;
using TutorHub.Application.Features.TutorApplications.RejectTutorApplication;
using TutorHub.Application.Features.TutorApplications.ResubmitTutorApplication;
using TutorHub.Application.Features.TutorApplications.SubmitTutorApplication;
using TutorHub.Application.Features.Tutors.GetTutorById;
using TutorHub.Application.Features.Tutors.GetTutors;
using TutorHub.Application.Features.Tutors.Resume;
using TutorHub.Application.Features.Tutors.UpdateMyProfile;
using TutorHub.Application.Features.Users.BanUser;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class MarketplaceSearchTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    private Service Offer(TutorProfile tutor, Subject subject, string title, decimal price)
    {
        var service = new Service
        {
            Id = Guid.NewGuid(), TutorProfileId = tutor.Id, SubjectId = subject.Id,
            Title = title, Description = "Test", TotalSessions = 3,
            SessionDurationMinutes = 60, Price = price, CreatedAt = DateTime.UtcNow
        };
        service.Publish();
        Db.Services.Add(service);
        return service;
    }

    [Fact]
    public async Task FiltersAndBothPriceSortsUseTheSamePublishedOffer()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, _, expensive) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var (_, other, reviewer) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, _, cheap) = await SeedHelper.SeedMarketplaceAsync(Db, other, reviewer.Id);
        Db.TutorSubjects.Add(new TutorSubject
        {
            TutorProfileId = other.Id, SubjectId = expensive.SubjectId, IsActive = true
        });
        await Db.SaveChangesAsync();
        var bySubject = new GetTutorsQuery(SubjectId: expensive.SubjectId);
        (await SendAsync(bySubject)).Items.Single().Id.Should().Be(tutor.Id);

        expensive.Price = 3_000_000;
        Offer(tutor, cheap.Subject, "English", 500_000);
        Offer(other, expensive.Subject, "IELTS", 2_000_000);
        Offer(other, expensive.Subject, "Advanced", 4_000_000);
        await Db.SaveChangesAsync();

        (await SendAsync(new GetTutorsQuery(SubjectId: expensive.SubjectId, MaxPrice: 1_000_000)))
            .Items.Should().BeEmpty();
        (await SendAsync(new GetTutorsQuery(CategoryId: expensive.Subject.CategoryId, MaxPrice: 1_000_000)))
            .Items.Should().BeEmpty();
        var asc = new GetTutorsQuery(SubjectId: expensive.SubjectId, SortBy: "price_asc");
        var page = await SendAsync(asc);
        page.Items.Last().Subjects.Should().BeEquivalentTo(new[] { cheap.Subject.Name, expensive.Subject.Name });
        page.Items.First().Subjects.Should().OnlyHaveUniqueItems();
        page.Items.Select(x => x.MinPrice).Should().Equal(2_000_000m, 3_000_000m);
        (await SendAsync(asc with { SortBy = "price_desc" })).Items.Select(x => x.Id).Should().Equal(tutor.Id, other.Id);
    }

    [Fact]
    public async Task SearchRanksPhrasesKeepsNamesAndNeverCombinesPackages()
    {
        var (user, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, _, first) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var (secondUser, second, reviewer) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        await SeedHelper.SeedMarketplaceAsync(Db, second, reviewer.Id);
        var key = Guid.NewGuid().ToString("N")[..10];
        first.Subject.Name = "Toán " + key;
        user.FullName = "Nguyễn Văn An";
        secondUser.FullName = "Nguyễn Toàn " + key;
        first.Title = "Python " + key;
        Offer(tutor, first.Subject, "Python " + key + " cơ bản", 900_000);
        Offer(tutor, first.Subject, "Python nâng cao " + key, 900_000);
        Offer(tutor, first.Subject, "C++ 100%_AI", 900_000);
        await Db.SaveChangesAsync();

        var tutors = await SendAsync(new GetTutorsQuery(Search: "toan " + key));
        tutors.Items.Select(t => t.Id).Should().Equal(tutor.Id, second.Id);
        (await SendAsync(new GetTutorsQuery(Search: "nguyen an", SubjectId: first.SubjectId)))
            .Items.Single().Id.Should().Be(tutor.Id);
        (await SendAsync(new GetTutorsQuery(Search: "python C++", SubjectId: first.SubjectId)))
            .Items.Should().BeEmpty();
        var search = new GetPublicServicesQuery(SubjectId: first.SubjectId, Search: "python " + key);
        (await SendAsync(search)).Items.Select(s => s.Title).Should().Equal(first.Title,
            "Python " + key + " cơ bản", "Python nâng cao " + key);
        (await SendAsync(search with { PageSize = 1, PageNumber = 2 })).Items.Single().Title.Should().EndWith("cơ bản");
        (await SendAsync(search with { Search = "python co ban" })).Items.Should().ContainSingle();
        (await SendAsync(search with { Search = "C++ %_" })).Items.Should().ContainSingle();
        (await SendAsync(search with { Search = "python %" })).Items.Should().BeEmpty();
    }
}

public class PublicDetailVisibilityTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task OwnerPreviewDraft_RemainsPrivateUntilPublished()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, _, published) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        var draft = new Service
        {
            Id = Guid.NewGuid(),
            TutorProfileId = tutor.Id,
            SubjectId = published.SubjectId,
            Title = "Private Draft Service",
            Description = "Private draft",
            TotalSessions = 4,
            SessionDurationMinutes = 60,
            Price = 400_000m
        };
        Db.Services.Add(draft);
        await Db.SaveChangesAsync();

        var ownerResult = await SendAsync(new GetServiceDetailQuery(draft.Id, tutorUser.Id));
        ownerResult.Title.Should().Be("Private Draft Service");
        ownerResult.Status.Should().Be(ServiceStatus.Draft.ToString());

        var anonBeforePublish = () => SendAsync(new GetServiceDetailQuery(draft.Id, null));
        await anonBeforePublish.Should().ThrowAsync<NotFoundException>();

        var trackedDraft = await Db.Services.SingleAsync(s => s.Id == draft.Id);
        trackedDraft.Publish();
        await Db.SaveChangesAsync();

        var anonAfterPublish = await SendAsync(new GetServiceDetailQuery(draft.Id, null));
        anonAfterPublish.Title.Should().Be("Private Draft Service");
        anonAfterPublish.Status.Should().Be(ServiceStatus.Published.ToString());
    }

    [Fact]
    public async Task TutorUpdateMyProfile_UpdatesTutorProfileAndRelatedServiceDetails()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        var initialService = await SendAsync(new GetServiceDetailQuery(service.Id, null));
        var initialTutor = await SendAsync(new GetTutorByIdQuery(tutor.Id));
        initialService.Tutor.Bio.Should().Be("Integration bio");
        initialTutor.Bio.Should().Be("Integration bio");

        // Tutor updates profile via Tutors/UpdateMyProfile.
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        await SendAsync(new UpdateMyProfileCommand(
            FullName: "Updated Tutor Name",
            Phone: null,
            AvatarUrl: null,
            Bio: "Brand new bio after edit",
            Education: "PhD Computer Science",
            ExperienceYears: 8));

        // Both TutorProfile and embedded tutor snapshot in ServiceDetail reflect the update immediately.
        SetCurrentUser(Guid.NewGuid(), UserRole.Student);
        var updatedTutor = await SendAsync(new GetTutorByIdQuery(tutor.Id));
        var updatedService = await SendAsync(new GetServiceDetailQuery(service.Id, null));

        updatedTutor.FullName.Should().Be("Updated Tutor Name");
        updatedTutor.Bio.Should().Be("Brand new bio after edit");
        updatedService.Tutor.FullName.Should().Be("Updated Tutor Name");
        updatedService.Tutor.Bio.Should().Be("Brand new bio after edit");
    }

    [Fact]
    public async Task BannedTutorAndSuspendedService_AreHiddenOnTheNextRead()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, _, service1) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        var service2 = new Service
        {
            Id = Guid.NewGuid(),
            TutorProfileId = tutor.Id,
            SubjectId = service1.SubjectId,
            Title = "Second Service To Suspend",
            Description = "Description",
            TotalSessions = 2,
            SessionDurationMinutes = 60,
            Price = 300_000m
        };
        service2.Publish();
        Db.Services.Add(service2);
        await Db.SaveChangesAsync();

        var initialProfile = await SendAsync(new GetTutorByIdQuery(tutor.Id));
        initialProfile.Services.Should().HaveCount(2);
        var initialService2 = await SendAsync(new GetServiceDetailQuery(service2.Id, null));
        initialService2.Id.Should().Be(service2.Id);

        // Suspend service2 directly in DB.
        var trackedS2 = await Db.Services.SingleAsync(s => s.Id == service2.Id);
        trackedS2.SuspendByAdmin();
        await Db.SaveChangesAsync();

        var s2Act = () => SendAsync(new GetServiceDetailQuery(service2.Id, null));
        await s2Act.Should().ThrowAsync<NotFoundException>();

        var profileAfterSuspend = await SendAsync(new GetTutorByIdQuery(tutor.Id));
        profileAfterSuspend.Services.Should().ContainSingle(s => s.Id == service1.Id);

        // Ban tutor via Admin command -> both TutorProfile and ServiceDetail immediately return 404.
        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new BanUserCommand(tutorUser.Id, "Confirmed severe policy violation"));

        SetCurrentUser(Guid.NewGuid(), UserRole.Student);
        var tutorAct = () => SendAsync(new GetTutorByIdQuery(tutor.Id));
        await tutorAct.Should().ThrowAsync<NotFoundException>();
        var service1Act = () => SendAsync(new GetServiceDetailQuery(service1.Id, null));
        await service1Act.Should().ThrowAsync<NotFoundException>();
    }
}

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

public class TutorApprovalWalletTests : IntegrationTestBase
{
    public TutorApprovalWalletTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Approval_CreatesOrReusesUsersWallet(bool hasStudentWallet)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = $"applicant.{Guid.NewGuid():N}@test.local",
            PasswordHash = SeedHelper.DemoPasswordHash,
            FullName = "Tutor Applicant",
            Role = UserRole.Student,
            Status = AccountStatus.Active,
            CreatedAt = DateTime.UtcNow
        };
        var admin = new User
        {
            Id = Guid.NewGuid(),
            Email = $"admin.{Guid.NewGuid():N}@test.local",
            PasswordHash = SeedHelper.DemoPasswordHash,
            FullName = "Integration Admin",
            Role = UserRole.Admin,
            Status = AccountStatus.Active,
            CreatedAt = DateTime.UtcNow
        };
        var student = new StudentProfile { Id = Guid.NewGuid(), UserId = user.Id, User = user };
        var application = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            User = user,
            Bio = "Experienced tutor",
            Education = "University",
            ExperienceYears = 2,
            SubmittedAt = DateTime.UtcNow
        };
        Db.Users.AddRange(user, admin);
        Db.StudentProfiles.Add(student);
        Db.TutorApplications.Add(application);
        if (hasStudentWallet)
        {
            var existingWallet = new Wallet
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                StudentProfileId = student.Id,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            existingWallet.CreditAvailable(125_000m, DateTime.UtcNow);
            Db.Wallets.Add(existingWallet);
        }
        await Db.SaveChangesAsync();

        SetCurrentUser(admin.Id, UserRole.Admin);
        await SendAsync(new ApproveTutorApplicationCommand(application.Id));

        var wallet = await Db.Wallets.AsNoTracking().SingleAsync(w => w.UserId == user.Id);
        var tutor = await Db.TutorProfiles.AsNoTracking().SingleAsync(t => t.UserId == user.Id);
        wallet.TutorProfileId.Should().Be(tutor.Id);
        wallet.AvailableBalance.Should().Be(hasStudentWallet ? 125_000m : 0m);
    }
}
