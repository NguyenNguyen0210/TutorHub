using TutorHub.Domain.Enums;

namespace TutorHub.Domain.Entities;

public class RefreshToken
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }
    public User User { get; set; } = default!;

    // only the HMAC-SHA256 hash of the opaque token is stored. The raw token
    // is returned to the client once and never persisted.
    public string TokenHash { get; set; } = default!;
    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public RevocationReason? RevocationReason { get; set; }

    public bool IsRevoked => RevokedAt != null;

    public bool IsExpiredAt(DateTime now) => now >= ExpiresAt;
    public bool IsActiveAt(DateTime now) => !IsRevoked && !IsExpiredAt(now);

    public void Revoke(DateTime now, RevocationReason reason)
    {
        RevokedAt = now;
        RevocationReason = reason;
    }
}
