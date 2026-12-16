using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Files;
using TutorHub.Application.Features.Media.CompleteUpload;
using TutorHub.Application.Features.Media.GenerateUploadUrl;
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
