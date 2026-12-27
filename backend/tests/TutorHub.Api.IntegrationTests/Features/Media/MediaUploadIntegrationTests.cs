using System.Net.Http.Headers;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Files;
using TutorHub.Application.Common.Security;
using TutorHub.Application.Features.Media.CompleteUpload;
using TutorHub.Application.Features.Media.GenerateUploadUrl;
using TutorHub.Application.Features.Media.GetPublicAvatar;
using TutorHub.Application.Features.Media.GetPublicCover;
using TutorHub.Application.Features.Media.GetPublicDemoVideo;
using TutorHub.Application.Features.Media.UploadMedia;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class CompleteUploadValidationTests : IntegrationTestBase
{
    private static readonly byte[] ValidMp4 =
    [
        0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70, 0x6D, 0x70, 0x34, 0x32,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
    ];

    public CompleteUploadValidationTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task CompleteUpload_RejectsFalseMetadataAndInvalidBytes_AndSupportsIdempotentRetryAfterStagingPromotion()
    {
        var (tutorUser, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var storage = Factory.Services.GetRequiredService<IObjectStorageService>();

        var presigned = await SendAsync(new GenerateUploadUrlCommand("demo.mp4", "video/mp4", ValidMp4.Length, MediaType.ServiceDemoVideo));
        var stagingKey = presigned.ObjectKey;
        stagingKey.Should().StartWith($"staging/demo-videos/{tutorUser.Id:D}/");

        await storage.UploadAsync(new MemoryStream(ValidMp4), stagingKey, "video/mp4");

        // Mismatched declared size triggers validation failure and cleans up invalid staging object.
        var wrongSize = () => SendAsync(new CompleteUploadCommand(stagingKey, "demo.mp4", "video/mp4", ValidMp4.Length + 1, MediaType.ServiceDemoVideo));
        await wrongSize.Should().ThrowAsync<BadRequestException>();
        (await storage.ExistsAsync(stagingKey)).Should().BeFalse();

        // Wrong MIME type rejected before handler.
        var wrongType = () => SendAsync(new CompleteUploadCommand(stagingKey, "demo.mp4", "image/jpeg", ValidMp4.Length, MediaType.ServiceDemoVideo));
        await wrongType.Should().ThrowAsync<AppValidationException>();

        // Invalid binary signature (disguised PDF) is rejected and deleted from staging.
        var disguisedPdf = "%PDF-1.7 not a video at all"u8.ToArray();
        await storage.UploadAsync(new MemoryStream(disguisedPdf), stagingKey, "video/mp4");
        var wrongBytes = () => SendAsync(new CompleteUploadCommand(stagingKey, "demo.mp4", "video/mp4", disguisedPdf.Length, MediaType.ServiceDemoVideo));
        await wrongBytes.Should().ThrowAsync<BadRequestException>();
        (await storage.ExistsAsync(stagingKey)).Should().BeFalse();

        // QuickTime (.mov) disguised as .mp4 is rejected.
        var quickTime = new byte[] { 0x00, 0x00, 0x00, 0x14, 0x66, 0x74, 0x79, 0x70, 0x71, 0x74, 0x20, 0x20 };
        await storage.UploadAsync(new MemoryStream(quickTime), stagingKey, "video/mp4");
        var qtAttempt = () => SendAsync(new CompleteUploadCommand(stagingKey, "demo.mp4", "video/mp4", quickTime.Length, MediaType.ServiceDemoVideo));
        await qtAttempt.Should().ThrowAsync<BadRequestException>();
        (await Db.Media.AsNoTracking().CountAsync(m => m.UploadedByUserId == tutorUser.Id)).Should().Be(0);

        // Valid MP4 is promoted from staging/ to tutors/{userId}/demo-videos/{uploadId}.mp4 and staging is cleaned up.
        await storage.UploadAsync(new MemoryStream(ValidMp4), stagingKey, "video/mp4");
        var accepted = await SendAsync(new CompleteUploadCommand(stagingKey, "demo.mp4", "video/mp4", ValidMp4.Length, MediaType.ServiceDemoVideo));
        accepted.FileSize.Should().Be(ValidMp4.Length);
        accepted.ObjectKey.Should().StartWith($"tutors/{tutorUser.Id:D}/demo-videos/");
        (await storage.ExistsAsync(stagingKey)).Should().BeFalse();
        (await storage.ExistsAsync(accepted.ObjectKey)).Should().BeTrue();

        // Idempotent retry AFTER staging deletion returns the same Media without creating duplicates or 500.
        var retried = await SendAsync(new CompleteUploadCommand(stagingKey, "demo.mp4", "video/mp4", ValidMp4.Length, MediaType.ServiceDemoVideo));
        retried.Id.Should().Be(accepted.Id);
        retried.ObjectKey.Should().Be(accepted.ObjectKey);
        (await Db.Media.AsNoTracking().CountAsync(m => m.ObjectKey == accepted.ObjectKey)).Should().Be(1);

        // Conflicting retry metadata (different file size) returns 409 Conflict.
        var conflictingRetry = () => SendAsync(new CompleteUploadCommand(stagingKey, "demo.mp4", "video/mp4", ValidMp4.Length + 10, MediaType.ServiceDemoVideo));
        await conflictingRetry.Should().ThrowAsync<ConflictException>();
    }
}

public class PublicAvatarTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task UploadedAvatar_HasAnonymousStableEndpoint_WithoutExposingOtherMedia()
    {
        var (_, _, owner) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(owner.Id, UserRole.Admin);
        using var image = new MemoryStream(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a8WQAAAAASUVORK5CYII="));
        var avatar = await SendAsync(new UploadMediaCommand(image, "avatar.png", "image/png", image.Length, MediaType.Avatar));
        SetCurrentUser(null, null, false);
        using var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await client.GetAsync($"/api/v1/media/{avatar.Id}/avatar");
        response.StatusCode.Should().Be(HttpStatusCode.Found);
        response.Headers.Location!.Host.Should().Be("storage.test");
        response.Headers.CacheControl!.Private.Should().BeTrue();
        response.Headers.CacheControl.MaxAge.Should().Be(TimeSpan.FromSeconds(300));
        var again = await client.GetAsync($"/api/v1/media/{avatar.Id}/avatar");
        again.StatusCode.Should().Be(HttpStatusCode.Found);
    }

    [Theory]
    [InlineData(MediaType.Certificate, true, MediaStatus.Active)]
    [InlineData(MediaType.General, false, MediaStatus.Active)]
    [InlineData(MediaType.Avatar, true, MediaStatus.Active)]
    [InlineData(MediaType.Avatar, false, MediaStatus.Deleted)]
    public async Task PublicEndpoint_RejectsPrivateNonAvatarAndDeletedMedia(MediaType type, bool isPrivate, MediaStatus status)
    {
        var (_, _, owner) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var media = new Media {
            Id = Guid.NewGuid(), UploadedByUserId = owner.Id, ObjectKey = $"test/{Guid.NewGuid()}",
            OriginalFileName = "private.png", ContentType = "image/png", FileSize = 100,
            StorageProvider = StorageProvider.LocalFileSystem, MediaType = type, IsPrivate = isPrivate,
            Status = status, CreatedAt = DateTime.UtcNow
        };
        Db.Media.Add(media);
        await Db.SaveChangesAsync();
        SetCurrentUser(null, null, false);
        var query = () => SendAsync(new GetPublicAvatarQuery(media.Id));
        await query.Should().ThrowAsync<NotFoundException>();
    }
}

public class ServiceCoverUploadTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    private static byte[] Png => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a8WQAAAAASUVORK5CYII=");

    [Fact]
    public async Task TutorUploadsBinaryCover_AndAnonymousStableUrlRefreshesStorageAccess()
    {
        var (owner, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(owner.Id, UserRole.Tutor);
        using var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(owner));
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("ServiceCover"), "mediaType");
        form.Add(new ByteArrayContent(Png), "file", "cover.png");
        var upload = await client.PostAsync("/api/v1/media/upload", form);
        upload.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await upload.Content.ReadAsStringAsync());
        var id = json.RootElement.GetProperty("data").GetProperty("id").GetGuid();
        var saved = await Db.Media.AsNoTracking().SingleAsync(x => x.Id == id);
        saved.MediaType.Should().Be(MediaType.ServiceCover);
        saved.IsPrivate.Should().BeFalse();
        saved.UploadedByUserId.Should().Be(owner.Id);
        saved.ObjectKey.Should().Contain($"tutors/{owner.Id}/covers/");
        client.DefaultRequestHeaders.Authorization = null;
        SetCurrentUser(null, null, false);
        for (var i = 0; i < 2; i++)
        {
            var image = await client.GetAsync($"/api/v1/media/{id}/cover");
            image.StatusCode.Should().Be(HttpStatusCode.Found);
            image.Headers.Location!.Host.Should().Be("storage.test");
            image.Headers.CacheControl!.Private.Should().BeTrue();
            image.Headers.CacheControl.MaxAge.Should().Be(TimeSpan.FromSeconds(300));
        }
        (await client.GetAsync($"/api/v1/media/{id}/avatar")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(MediaType.Certificate, true, MediaStatus.Active, "image/png")]
    [InlineData(MediaType.General, false, MediaStatus.Active, "image/png")]
    [InlineData(MediaType.Avatar, false, MediaStatus.Active, "image/png")]
    [InlineData(MediaType.ServiceCover, true, MediaStatus.Active, "image/png")]
    [InlineData(MediaType.ServiceCover, false, MediaStatus.Deleted, "image/png")]
    [InlineData(MediaType.ServiceCover, false, MediaStatus.Active, "application/pdf")]
    public async Task CoverEndpointNeverServesPrivateDocumentsOtherPurposesOrDeletedFiles(MediaType type, bool privacy, MediaStatus status, string mime)
    {
        var (_, _, owner) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var media = new Media { Id = Guid.NewGuid(), UploadedByUserId = owner.Id, ObjectKey = $"test/{Guid.NewGuid()}", OriginalFileName = "test.png", ContentType = mime, FileSize = 100, StorageProvider = StorageProvider.LocalFileSystem, MediaType = type, IsPrivate = privacy, Status = status, CreatedAt = DateTime.UtcNow };
        Db.Media.Add(media); await Db.SaveChangesAsync();
        SetCurrentUser(null, null, false);
        await Assert.ThrowsAsync<NotFoundException>(() => SendAsync(new GetPublicCoverQuery(media.Id)));
    }

    [Fact]
    public async Task CoverUploadRejectsNonTutorsDisguisedDocumentsOversizedFilesAndUnverifiedPresignedUploads()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        using var image = new MemoryStream(Png);
        SetCurrentUser(student.Id, UserRole.Student);
        await Assert.ThrowsAsync<ForbiddenException>(() => SendAsync(new UploadMediaCommand(image, "cover.png", "image/png", image.Length, MediaType.ServiceCover)));
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        using var fake = new MemoryStream("%PDF-1.7 This is a document, not an image."u8.ToArray());
        await Assert.ThrowsAsync<BadRequestException>(() => SendAsync(new UploadMediaCommand(fake, "cover.png", "image/png", fake.Length, MediaType.ServiceCover)));
        await Assert.ThrowsAsync<AppValidationException>(() => SendAsync(new UploadMediaCommand(image, "cover.png", "image/png", 5 * 1024 * 1024 + 1, MediaType.ServiceCover)));
        await Assert.ThrowsAsync<AppValidationException>(() => SendAsync(new UploadMediaCommand(image, "cover.pdf", "application/pdf", image.Length, MediaType.ServiceCover)));
        await Assert.ThrowsAsync<AppValidationException>(() => SendAsync(new GenerateUploadUrlCommand("cover.png", "image/png", image.Length, MediaType.ServiceCover)));
        await Assert.ThrowsAsync<AppValidationException>(() => SendAsync(new CompleteUploadCommand($"general/{tutorUser.Id}/fake.png", "cover.png", "image/png", image.Length, MediaType.ServiceCover)));
        (await Db.Media.CountAsync(x => x.UploadedByUserId == tutorUser.Id)).Should().Be(0);
    }
}

public class ServiceDemoVideoUploadTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    // ISO BMFF header: size + 'ftyp' + brand 'mp42'. Enough for signature validation.
    private static byte[] Mp4 =>
    [
        0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70, 0x6D, 0x70, 0x34, 0x32,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
    ];

    [Fact]
    public async Task TutorUploadsMp4ViaPresignedStaging_AndAnonymousPlaybackUrlRedirectsToStorage()
    {
        var (owner, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(owner.Id, UserRole.Tutor);
        var storage = Factory.Services.GetRequiredService<IObjectStorageService>();

        // 1. Request presigned PUT URL targeting staging/ prefix.
        var presigned = await SendAsync(new GenerateUploadUrlCommand("demo.mp4", "video/mp4", Mp4.Length, MediaType.ServiceDemoVideo));
        presigned.ObjectKey.Should().StartWith($"staging/demo-videos/{owner.Id:D}/");

        // 2. Simulate direct browser PUT to object storage staging.
        await storage.UploadAsync(new MemoryStream(Mp4), presigned.ObjectKey, "video/mp4");

        // 3. Complete upload -> validates Range header, copies with ETag guard to final key, deletes staging.
        var completed = await SendAsync(new CompleteUploadCommand(presigned.ObjectKey, "demo.mp4", "video/mp4", Mp4.Length, MediaType.ServiceDemoVideo));
        var id = completed.Id;

        var saved = await Db.Media.AsNoTracking().SingleAsync(x => x.Id == id);
        saved.MediaType.Should().Be(MediaType.ServiceDemoVideo);
        saved.ContentType.Should().Be("video/mp4");
        saved.IsPrivate.Should().BeFalse();
        saved.UploadedByUserId.Should().Be(owner.Id);
        saved.ObjectKey.Should().StartWith($"tutors/{owner.Id:D}/demo-videos/");

        SetCurrentUser(null, null, false);
        using var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var playback = await client.GetAsync($"/api/v1/media/{id}/demo-video");
        playback.StatusCode.Should().Be(HttpStatusCode.Found);
        playback.Headers.Location!.Host.Should().Be("storage.test");
        playback.Headers.Location.AbsolutePath.Should().Contain("demo-videos");
        playback.Headers.CacheControl!.Private.Should().BeTrue();
        playback.Headers.CacheControl.MaxAge.Should().Be(TimeSpan.FromSeconds(300));

        // A demo video must not leak through the image/document endpoints.
        (await client.GetAsync($"/api/v1/media/{id}/cover")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/api/v1/media/{id}/avatar")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(MediaType.ServiceCover, false, MediaStatus.Active, "video/mp4")]
    [InlineData(MediaType.General, false, MediaStatus.Active, "video/mp4")]
    [InlineData(MediaType.ServiceDemoVideo, true, MediaStatus.Active, "video/mp4")]
    [InlineData(MediaType.ServiceDemoVideo, false, MediaStatus.Deleted, "video/mp4")]
    [InlineData(MediaType.ServiceDemoVideo, false, MediaStatus.Active, "application/pdf")]
    public async Task PlaybackEndpointNeverServesOtherPurposesPrivateOrDeletedFiles(
        MediaType type, bool privacy, MediaStatus status, string mime)
    {
        var (_, _, owner) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var media = new Media
        {
            Id = Guid.NewGuid(),
            UploadedByUserId = owner.Id,
            ObjectKey = $"test/{Guid.NewGuid()}",
            OriginalFileName = "demo.mp4",
            ContentType = mime,
            FileSize = 100,
            StorageProvider = StorageProvider.LocalFileSystem,
            MediaType = type,
            IsPrivate = privacy,
            Status = status,
            CreatedAt = DateTime.UtcNow
        };
        Db.Media.Add(media);
        await Db.SaveChangesAsync();

        SetCurrentUser(null, null, false);
        await Assert.ThrowsAsync<NotFoundException>(() => SendAsync(new GetPublicDemoVideoQuery(media.Id)));
    }

    [Fact]
    public async Task DemoVideoUploadRejectsNonTutorsProxyUploadsWrongFormatsOversizedFilesAndForeignStagingKeys()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        // Students cannot request presigned upload URLs for demo videos.
        SetCurrentUser(student.Id, UserRole.Student);
        await Assert.ThrowsAsync<ForbiddenException>(() => SendAsync(
            new GenerateUploadUrlCommand("demo.mp4", "video/mp4", Mp4.Length, MediaType.ServiceDemoVideo)));

        SetCurrentUser(tutorUser.Id, UserRole.Tutor);

        // Proxy /media/upload rejects ServiceDemoVideo (must use presigned direct upload).
        using var video = new MemoryStream(Mp4);
        await Assert.ThrowsAsync<AppValidationException>(() => SendAsync(
            new UploadMediaCommand(video, "demo.mp4", "video/mp4", video.Length, MediaType.ServiceDemoVideo)));

        // Non-MP4 extension and > 100 MB size rejected before signing.
        await Assert.ThrowsAsync<AppValidationException>(() => SendAsync(
            new GenerateUploadUrlCommand("demo.mov", "video/quicktime", 1024, MediaType.ServiceDemoVideo)));
        await Assert.ThrowsAsync<AppValidationException>(() => SendAsync(
            new GenerateUploadUrlCommand("demo.mp4", "video/mp4", 100L * 1024 * 1024 + 1, MediaType.ServiceDemoVideo)));

        // Non-staging key or another user's staging key is forbidden.
        await Assert.ThrowsAsync<ForbiddenException>(() => SendAsync(
            new CompleteUploadCommand($"tutors/{tutorUser.Id:D}/demo-videos/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.mp4", "demo.mp4", "video/mp4", 1024, MediaType.ServiceDemoVideo)));
        await Assert.ThrowsAsync<ForbiddenException>(() => SendAsync(
            new CompleteUploadCommand($"staging/demo-videos/{student.Id:D}/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.mp4", "demo.mp4", "video/mp4", 1024, MediaType.ServiceDemoVideo)));

        (await Db.Media.CountAsync(x => x.UploadedByUserId == tutorUser.Id)).Should().Be(0);
    }
}
