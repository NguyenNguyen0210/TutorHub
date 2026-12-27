namespace TutorHub.Application.Features.Wishlist.DTOs;

public record WishlistIdsDto(IReadOnlyList<Guid> TutorIds, IReadOnlyList<Guid> ServiceIds);
