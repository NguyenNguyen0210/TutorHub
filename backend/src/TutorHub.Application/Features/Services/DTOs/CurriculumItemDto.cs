namespace TutorHub.Application.Features.Services.DTOs;

public record CurriculumItemDto(
    int SessionIndex,
    string Title,
    string? Description,
    List<string>? KeyTopics,
    int DurationMinutes
);
