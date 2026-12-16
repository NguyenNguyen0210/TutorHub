using FluentAssertions;
using TutorHub.Application.Common.Files;
using TutorHub.Application.Features.Media.GenerateUploadUrl;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.UnitTests.Features.Media;

public class GenerateUploadUrlValidatorTests
{
    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void MissingOrInvalidSize_IsRejected(long size)
    {
        var result = new GenerateUploadUrlCommandValidator().Validate(
            new GenerateUploadUrlCommand("demo.mp4", "video/mp4", size, MediaType.ServiceDemoVideo));
        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void OversizedVideo_IsRejectedBeforeSigning()
    {
        var result = new GenerateUploadUrlCommandValidator().Validate(
            new GenerateUploadUrlCommand("demo.mp4", "video/mp4", UploadLimits.ServiceDemoVideoMaxBytes + 1, MediaType.ServiceDemoVideo));
        result.IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("photo.png", "image/png", MediaType.General)]
    [InlineData("avatar.jpg", "image/jpeg", MediaType.Avatar)]
    [InlineData("cover.png", "image/png", MediaType.ServiceCover)]
    [InlineData("cert.pdf", "application/pdf", MediaType.Certificate)]
    [InlineData("demo.mov", "video/quicktime", MediaType.ServiceDemoVideo)]
    public void NonDemoVideoOrWrongFormat_IsRejectedForDirectUpload(string fileName, string contentType, MediaType type)
    {
        var result = new GenerateUploadUrlCommandValidator().Validate(
            new GenerateUploadUrlCommand(fileName, contentType, 1024, type));
        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidDemoVideoWithinBudget_IsAccepted()
    {
        var result = new GenerateUploadUrlCommandValidator().Validate(
            new GenerateUploadUrlCommand("demo.mp4", "video/mp4", UploadLimits.ServiceDemoVideoMaxBytes, MediaType.ServiceDemoVideo));
        result.IsValid.Should().BeTrue();
    }
}
