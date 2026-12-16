using FluentValidation;
using TutorHub.Application.Common.Files;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Media.CompleteUpload;

public class CompleteUploadCommandValidator : AbstractValidator<CompleteUploadCommand>
{
    public CompleteUploadCommandValidator()
    {
        RuleFor(x => x.MediaType)
            .Equal(MediaType.ServiceDemoVideo)
            .WithMessage("Direct upload completion is only enabled for service demo videos.");

        RuleFor(x => x.ObjectKey)
            .NotEmpty().WithMessage("Object key is required.");

        RuleFor(x => x.OriginalFileName)
            .NotEmpty().WithMessage("Original file name is required.")
            .Must(name => UploadLimits.ServiceDemoVideoExtensions.Contains(Path.GetExtension(name ?? ""), StringComparer.OrdinalIgnoreCase))
            .WithMessage("Video demo phải là tệp .mp4.");

        RuleFor(x => x.ContentType)
            .NotEmpty().WithMessage("Content-Type is required.")
            .Must(ct => UploadLimits.ServiceDemoVideoMimeTypes.Contains(ct, StringComparer.OrdinalIgnoreCase))
            .WithMessage("Video demo phải có định dạng video/mp4.");

        RuleFor(x => x.FileSize)
            .GreaterThan(0).WithMessage("File size must be greater than 0.")
            .LessThanOrEqualTo(UploadLimits.ServiceDemoVideoMaxBytes)
            .WithMessage("Video demo vượt quá giới hạn 100MB.");
    }
}
