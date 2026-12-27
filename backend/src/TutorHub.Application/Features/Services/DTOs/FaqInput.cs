namespace TutorHub.Application.Features.Services.DTOs;

/// <summary>
/// FAQ entry supplied on create/update. Mirrors
/// <see cref="Features.Services.DTOs.FaqItemDto"/>.
/// </summary>
public record FaqInput(
    string Question,
    string Answer
);
