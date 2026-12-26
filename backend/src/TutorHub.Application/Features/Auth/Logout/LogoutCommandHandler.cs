using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Auth.Logout;

public class LogoutCommandHandler : IRequestHandler<LogoutCommand, bool>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IRefreshTokenHasher _refreshTokenHasher;

    public LogoutCommandHandler(IAppDbContext context, IClock clock, IRefreshTokenHasher refreshTokenHasher)
    {
        _context = context;
        _clock = clock;
        _refreshTokenHasher = refreshTokenHasher;
    }

    public async Task<bool> Handle(LogoutCommand request, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        // Match on the stored hash, never on the raw token.
        var presentedTokenHash = _refreshTokenHasher.Hash(request.RefreshToken);

        var token = await _context.RefreshTokens
            .FirstOrDefaultAsync(r => r.TokenHash == presentedTokenHash, cancellationToken);

        if (token == null)
        {
            throw new NotFoundException("Refresh token not found.");
        }

        if (!token.IsActiveAt(now))
        {
            return true;
        }

        token.Revoke(now, RevocationReason.LoggedOut);

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Token was already revoked concurrently (e.g., double logout or concurrent rotation).
            return true;
        }

        return true;
    }
}
