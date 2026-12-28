namespace TutorHub.Api.Contracts.Categories;

public record CreateCategoryRequest(
    string Name,
    string? Description = null
);
