using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Wishlist.RemoveWishlistItem;

public class RemoveWishlistItemCommandHandler : IRequestHandler<RemoveWishlistItemCommand, bool>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public RemoveWishlistItemCommandHandler(IAppDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<bool> Handle(RemoveWishlistItemCommand request, CancellationToken cancellationToken)
    {
        var currentUserId = _currentUserService.UserIdOrThrow();

        var query = _context.WishlistItems.Where(w =>
            w.UserId == currentUserId &&
            ((request.ItemType == WishlistItemType.Tutor && w.TutorProfileId == request.ItemId) ||
             (request.ItemType == WishlistItemType.Service && w.ServiceId == request.ItemId)));

        // Users can always remove any wishlist entry (even if the tutor/service is no longer available).
        // ExecuteDeleteAsync deletes directly in PostgreSQL without loading into the ChangeTracker.
        if (_context.Database != null && _context.Database.IsRelational())
        {
            var affectedRows = await query.ExecuteDeleteAsync(cancellationToken);
            return affectedRows > 0;
        }

        var item = await query.FirstOrDefaultAsync(cancellationToken);
        if (item == null) return false;

        _context.WishlistItems.Remove(item);
        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
