namespace TutorHub.Api.Contracts.Categories;

public record UpdateCategoryRequest(
    string Name,
    string? Description = null,
    bool IsActive = true
);
