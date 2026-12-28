using TutorHub.Domain.Enums;

namespace TutorHub.Api.Contracts.Media;

public record CompleteUploadRequest(
    string ObjectKey,
    string OriginalFileName,
    string ContentType,
    long FileSize,
    MediaType MediaType
);
