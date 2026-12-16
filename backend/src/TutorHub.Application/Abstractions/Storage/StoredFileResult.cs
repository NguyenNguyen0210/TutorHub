namespace TutorHub.Application.Abstractions.Storage;

public record StoredFileResult(
    string ObjectKey,
    long Size,
    string ContentType,
    string? ETag
);