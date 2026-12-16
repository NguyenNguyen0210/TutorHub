using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Media.CompleteUpload;
using TutorHub.Application.Features.Media.GenerateUploadUrl;
using TutorHub.Application.Features.Media.GetPublicDemoVideo;
using TutorHub.Application.Features.Media.UploadMedia;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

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

        // 2. Simulate direct browser PUT to R2 staging.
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
