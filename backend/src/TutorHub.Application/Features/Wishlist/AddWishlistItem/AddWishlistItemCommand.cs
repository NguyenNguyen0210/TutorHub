using MediatR;
using TutorHub.Application.Features.Wishlist.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Wishlist.AddWishlistItem;

public record AddWishlistItemCommand(WishlistItemType ItemType, Guid ItemId) : IRequest<WishlistActionResultDto>;
