using MediatR;

namespace TutorHub.Application.Features.Categories.DeleteCategory;

public record DeleteCategoryCommand(
    Guid Id
) : IRequest<Unit>;
