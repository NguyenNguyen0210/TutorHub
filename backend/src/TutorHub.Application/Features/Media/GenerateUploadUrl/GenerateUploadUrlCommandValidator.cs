using FluentValidation;
using TutorHub.Application.Common.Files;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Media.GenerateUploadUrl;

public class GenerateUploadUrlCommandValidator : AbstractValidator<GenerateUploadUrlCommand>
{
    public GenerateUploadUrlCommandValidator()
    {
        RuleFor(x => x.MediaType)
            .Equal(MediaType.ServiceDemoVideo)
            .WithMessage("Direct presigned upload is only enabled for service demo videos. Upload smaller files via /media/upload.");

        RuleFor(x => x.FileName)
            .NotEmpty().WithMessage("File name is required.")
            .Must(HaveAllowedVideoExtension)
            .WithMessage("Video demo phải là tệp .mp4.");

        RuleFor(x => x.ContentType)
            .NotEmpty().WithMessage("Content-Type is required.")
            .Must(ct => UploadLimits.ServiceDemoVideoMimeTypes.Contains(ct, StringComparer.OrdinalIgnoreCase))
            .WithMessage("Video demo phải có định dạng video/mp4.");

        RuleFor(x => x.EstimatedSize)
            .GreaterThan(0).WithMessage("File size must be greater than 0.")
            .LessThanOrEqualTo(UploadLimits.ServiceDemoVideoMaxBytes)
            .WithMessage("Video demo vượt quá giới hạn 100MB.");
    }

    private static bool HaveAllowedVideoExtension(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        var ext = Path.GetExtension(fileName);
        return UploadLimits.ServiceDemoVideoExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }
}
