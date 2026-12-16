using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Services.AdminForceUnpublishService;
using TutorHub.Application.Features.Services.GetServiceDetail;
using TutorHub.Application.Features.Tutors.GetTutorById;
using TutorHub.Application.Features.Tutors.UpdateMyProfile;
using TutorHub.Application.Features.Users.BanUser;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class HybridCacheIntegrationTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task OwnerPreviewDraft_DoesNotPollutePublicCache_AndAnonymousGets404WithoutCaching()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, _, published) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        var draft = new Service
        {
            Id = Guid.NewGuid(),
            TutorProfileId = tutor.Id,
            SubjectId = published.SubjectId,
            Title = "Private Draft Service",
            Description = "Should never leak to public cache",
            TotalSessions = 4,
            SessionDurationMinutes = 60,
            Price = 400_000m
        };
        Db.Services.Add(draft);
        await Db.SaveChangesAsync();

        // Owner preview succeeds on Draft without populating public cache.
        var ownerResult = await SendAsync(new GetServiceDetailQuery(draft.Id, tutorUser.Id));
        ownerResult.Title.Should().Be("Private Draft Service");
        ownerResult.Status.Should().Be(ServiceStatus.Draft.ToString());

        // Anonymous caller gets 404 (not leaked from owner preview, and 404 is not cached).
        var anonBeforePublish = () => SendAsync(new GetServiceDetailQuery(draft.Id, null));
        await anonBeforePublish.Should().ThrowAsync<NotFoundException>();

        // Publishing makes it immediately visible to anonymous callers (proving 404 was not cached).
        var trackedDraft = await Db.Services.SingleAsync(s => s.Id == draft.Id);
        trackedDraft.Publish();
        await Db.SaveChangesAsync();

        var anonAfterPublish = await SendAsync(new GetServiceDetailQuery(draft.Id, null));
        anonAfterPublish.Title.Should().Be("Private Draft Service");
        anonAfterPublish.Status.Should().Be(ServiceStatus.Published.ToString());
    }

    [Fact]
    public async Task TutorUpdateMyProfile_InvalidatesBothTutorProfileAndRelatedServiceDetailCaches()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        // Warm both public caches.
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
    public async Task BannedTutorAndSuspendedService_AreHiddenImmediatelyEvenWhenCachesAreWarm()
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

        // Warm both ServiceDetail and TutorProfile caches.
        var warmedProfile = await SendAsync(new GetTutorByIdQuery(tutor.Id));
        warmedProfile.Services.Should().HaveCount(2);
        var warmedService2 = await SendAsync(new GetServiceDetailQuery(service2.Id, null));
        warmedService2.Id.Should().Be(service2.Id);

        // Suspend service2 directly in DB (simulating another instance's L1 still holding stale DTO).
        var trackedS2 = await Db.Services.SingleAsync(s => s.Id == service2.Id);
        trackedS2.SuspendByAdmin();
        await Db.SaveChangesAsync();

        // Even WITHOUT cache invalidation, live visibility check hides service2 from both ServiceDetail and TutorProfileDto.Services.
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
