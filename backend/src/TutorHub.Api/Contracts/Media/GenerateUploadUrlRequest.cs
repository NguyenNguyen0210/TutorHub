using TutorHub.Domain.Enums;

namespace TutorHub.Api.Contracts.Media;

public record GenerateUploadUrlRequest(
    string FileName,
    string ContentType,
    long EstimatedSize,
    MediaType MediaType
);
