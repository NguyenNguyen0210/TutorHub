namespace TutorHub.Application.Features.Services.DTOs;

/// <summary>
/// Per-session curriculum item supplied on create/update. Shapes mirror
/// <see cref="Features.Services.DTOs.CurriculumItemDto"/> except DurationMinutes is
/// optional here: when omitted the service's SessionDurationMinutes applies.
/// </summary>
public record CurriculumItemInput(
    int SessionIndex,
    string Title,
    string? Description = null,
    List<string>? KeyTopics = null,
    int? DurationMinutes = null
);
