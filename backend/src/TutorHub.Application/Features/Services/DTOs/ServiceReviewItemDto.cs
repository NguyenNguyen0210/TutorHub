namespace TutorHub.Application.Features.Services.DTOs;

public record ServiceReviewItemDto(
    Guid Id,
    string StudentName,
    string? StudentAvatarUrl,
    int Rating,
    string? Comment,
    DateTime CreatedAt,
    string? TutorReply,
    DateTime? TutorRepliedAt
);
