using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Files;
using TutorHub.Application.Features.Media.DeleteMedia;
using TutorHub.Application.Features.Media.GenerateUploadUrl;
using TutorHub.Application.Features.Media.GetMediaUrl;
using TutorHub.Application.Features.Media.GetPublicDemoVideo;
using TutorHub.Application.Features.Media.UploadMedia;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using TutorHub.Infrastructure.Persistence;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Media;

public class MediaPipelineTests
{
    private static readonly byte[] ValidPng =
        Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a8WQAAAAASUVORK5CYII=");

    private static AppDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Fact]
    public async Task UploadMedia_WhenDbSaveFails_RollsBackUploadedObjectInStorage()
    {
        var user = new StubCurrentUserService().Set(Guid.NewGuid(), UserRole.Tutor);
        string? uploadedKey = null;

        var storage = new Mock<IObjectStorageService>();
        storage.SetupGet(s => s.Provider).Returns(StorageProvider.CloudflareR2);
        storage.Setup(s => s.UploadAsync(It.IsAny<Stream>(), It.IsAny<string>(), "image/png", It.IsAny<CancellationToken>()))
            .Callback<Stream, string, string, CancellationToken>((_, key, _, _) => uploadedKey = key)
            .ReturnsAsync((Stream s, string key, string ct, CancellationToken _) => new StoredFileResult(key, s.Length, ct, "\"etag\""));
        storage.Setup(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var dbMock = new Mock<IAppDbContext>();
        var mediaSet = new Mock<DbSet<Domain.Entities.Media>>();
        dbMock.Setup(d => d.Media).Returns(mediaSet.Object);
        dbMock.Setup(d => d.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateException("Simulated DB failure"));

        var handler = new UploadMediaCommandHandler(
            dbMock.Object,
            StubClock.Instance,
            storage.Object,
            NullLogger<UploadMediaCommandHandler>.Instance,
            user);

        using var stream = new MemoryStream(ValidPng);
        var act = () => handler.Handle(
            new UploadMediaCommand(stream, "cover.png", "image/png", ValidPng.Length, MediaType.ServiceCover),
            CancellationToken.None);

        await act.Should().ThrowAsync<DbUpdateException>();
        uploadedKey.Should().NotBeNullOrWhiteSpace();
        storage.Verify(s => s.DeleteAsync(uploadedKey!, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task MediaUrlOptions_AreRespectedAcrossPresignedAndDownloadHandlers()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new MediaUrlOptions
        {
            PresignedUrlExpirationMinutes = 25,
            VideoUrlExpirationMinutes = 90
        });

        var storage = new Mock<IObjectStorageService>();
        storage.Setup(s => s.GenerateUploadUrlAsync(It.IsAny<string>(), "video/mp4", 1024, TimeSpan.FromMinutes(25), It.IsAny<CancellationToken>()))
            .ReturnsAsync("https://r2.test/put");
        storage.Setup(s => s.GenerateDownloadUrlAsync("tutors/demo.mp4", TimeSpan.FromMinutes(90), It.IsAny<CancellationToken>()))
            .ReturnsAsync("https://r2.test/get-video");
        storage.Setup(s => s.GenerateDownloadUrlAsync("tutors/cert.pdf", TimeSpan.FromMinutes(25), It.IsAny<CancellationToken>()))
            .ReturnsAsync("https://r2.test/get-cert");

        var tutor = new StubCurrentUserService().Set(Guid.NewGuid(), UserRole.Tutor);
        var genHandler = new GenerateUploadUrlCommandHandler(storage.Object, tutor, options);
        var uploadUrl = await genHandler.Handle(new GenerateUploadUrlCommand("demo.mp4", "video/mp4", 1024, MediaType.ServiceDemoVideo), CancellationToken.None);
        uploadUrl.ExpiresInMinutes.Should().Be(25);
        uploadUrl.ObjectKey.Should().StartWith($"staging/demo-videos/{tutor.UserId:D}/");

        await using var db = CreateDb();
        var video = new Domain.Entities.Media
        {
            Id = Guid.NewGuid(), ObjectKey = "tutors/demo.mp4", OriginalFileName = "demo.mp4",
            ContentType = "video/mp4", FileSize = 1024, MediaType = MediaType.ServiceDemoVideo,
            IsPrivate = false, Status = MediaStatus.Active, UploadedByUserId = tutor.UserId!.Value
        };
        var cert = new Domain.Entities.Media
        {
            Id = Guid.NewGuid(), ObjectKey = "tutors/cert.pdf", OriginalFileName = "cert.pdf",
            ContentType = "application/pdf", FileSize = 512, MediaType = MediaType.Certificate,
            IsPrivate = true, Status = MediaStatus.Active, UploadedByUserId = tutor.UserId!.Value
        };
        db.Media.AddRange(video, cert);
        await db.SaveChangesAsync();

        var publicVideoUrl = await new GetPublicDemoVideoQueryHandler(db, storage.Object, options)
            .Handle(new GetPublicDemoVideoQuery(video.Id), CancellationToken.None);
        publicVideoUrl.Should().Be("https://r2.test/get-video");

        var certDto = await new GetMediaUrlQueryHandler(db, storage.Object, tutor, options)
            .Handle(new GetMediaUrlQuery(cert.Id), CancellationToken.None);
        certDto.AccessUrl.Should().Be("https://r2.test/get-cert");

        // Another user cannot access private certificate
        var stranger = new StubCurrentUserService().Set(Guid.NewGuid(), UserRole.Student);
        var forbidden = () => new GetMediaUrlQueryHandler(db, storage.Object, stranger, options)
            .Handle(new GetMediaUrlQuery(cert.Id), CancellationToken.None);
        await forbidden.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task DeleteMedia_BlocksReferencedAvatarCoverVideoAndActiveCertificates_AllowsRejectedCertificate()
    {
        await using var db = CreateDb();
        var ownerUser = new UserBuilder().WithRole(UserRole.Tutor).WithStatus(AccountStatus.Active).Build();
        var avatarId = Guid.NewGuid();
        var coverId = Guid.NewGuid();
        var videoId = Guid.NewGuid();
        var pendingCertId = Guid.NewGuid();
        var approvedCertId = Guid.NewGuid();
        var rejectedCertId = Guid.NewGuid();

        ownerUser.AvatarUrl = $"https://api.tutorhub.vn/api/v1/media/{avatarId:D}/avatar";
        db.Users.Add(ownerUser);

        var service = new Service
        {
            Id = Guid.NewGuid(),
            TutorProfileId = Guid.NewGuid(),
            SubjectId = Guid.NewGuid(),
            Title = "Math",
            Description = "Desc",
            TotalSessions = 4,
            SessionDurationMinutes = 60,
            Price = 1000000m,
            CoverImageUrl = $"/api/v1/media/{coverId:D}/cover",
            TrialVideoUrl = $"https://api.tutorhub.vn/api/v1/media/{videoId:D}/demo-video",
            CreatedAt = DateTime.UtcNow
        };
        db.Services.Add(service);

        var pendingApp = new TutorApplication
        {
            Id = Guid.NewGuid(), UserId = ownerUser.Id, Bio = "Bio", Education = "Edu",
            ExperienceYears = 2, SubmittedAt = DateTime.UtcNow,
            DocumentsJson = JsonSerializer.Serialize(new[] { new { id = pendingCertId, mediaId = pendingCertId } })
        };
        var approvedApp = new TutorApplication
        {
            Id = Guid.NewGuid(), UserId = ownerUser.Id, Bio = "Bio", Education = "Edu",
            ExperienceYears = 2, SubmittedAt = DateTime.UtcNow,
            DocumentsJson = JsonSerializer.Serialize(new[] { new { id = approvedCertId, mediaId = approvedCertId } })
        };
        approvedApp.Approve(Guid.NewGuid());
        var rejectedApp = new TutorApplication
        {
            Id = Guid.NewGuid(), UserId = ownerUser.Id, Bio = "Bio", Education = "Edu",
            ExperienceYears = 2, SubmittedAt = DateTime.UtcNow,
            DocumentsJson = JsonSerializer.Serialize(new[] { new { id = rejectedCertId, mediaId = rejectedCertId } })
        };
        rejectedApp.Reject("Blurry photo", Guid.NewGuid());
        db.TutorApplications.AddRange(pendingApp, approvedApp, rejectedApp);

        Domain.Entities.Media MakeMedia(Guid id, MediaType type, string key) => new()
        {
            Id = id, ObjectKey = key, OriginalFileName = "file", ContentType = "image/png",
            FileSize = 100, MediaType = type, IsPrivate = type == MediaType.Certificate,
            Status = MediaStatus.Active, UploadedByUserId = ownerUser.Id, CreatedAt = DateTime.UtcNow
        };

        db.Media.AddRange(
            MakeMedia(avatarId, MediaType.Avatar, "profiles/avatar.png"),
            MakeMedia(coverId, MediaType.ServiceCover, "tutors/cover.png"),
            MakeMedia(videoId, MediaType.ServiceDemoVideo, "tutors/demo.mp4"),
            MakeMedia(pendingCertId, MediaType.Certificate, "tutors/pending.pdf"),
            MakeMedia(approvedCertId, MediaType.Certificate, "tutors/approved.pdf"),
            MakeMedia(rejectedCertId, MediaType.Certificate, "tutors/rejected.pdf"));
        await db.SaveChangesAsync();

        var storage = new Mock<IObjectStorageService>();
        var currentUser = new StubCurrentUserService().Set(ownerUser.Id, UserRole.Tutor);
        var handler = new DeleteMediaCommandHandler(db, StubClock.Instance, storage.Object, currentUser);

        foreach (var blockedId in new[] { avatarId, coverId, videoId, pendingCertId, approvedCertId })
        {
            var act = () => handler.Handle(new DeleteMediaCommand(blockedId), CancellationToken.None);
            await act.Should().ThrowAsync<ConflictException>();
        }

        storage.Verify(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

        // Certificate referenced ONLY by a Rejected application may be deleted.
        var deleted = await handler.Handle(new DeleteMediaCommand(rejectedCertId), CancellationToken.None);
        deleted.Should().BeTrue();
        storage.Verify(s => s.DeleteAsync("tutors/rejected.pdf", It.IsAny<CancellationToken>()), Times.Once);
    }
}
