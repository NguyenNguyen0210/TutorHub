namespace TutorHub.Application.Features.Services.DTOs;

public record ServiceSubjectDto(
    Guid Id,
    string Name,
    Guid CategoryId,
    string CategoryName
);
