using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Auth.DTOs;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using RefreshTokenEntity = TutorHub.Domain.Entities.RefreshToken;

namespace TutorHub.Application.Features.Auth.Login;

public class LoginCommandHandler : IRequestHandler<LoginCommand, AuthResponseDto>
{
    // Valid BCrypt workFactor-12 hash used to equalize verification timing for
    // unknown or already-locked accounts without acquiring a database lock.
    public const string DummyPasswordHash = "$2a$12$R9h/cIPz0gi.URNNX3kh2OPST9/PgBkqquzi.Ss7KIUgO2t0jWMUW";

    private readonly ITransactionLock _transactionLock;
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IJwtService _jwtService;
    private readonly IRefreshTokenHasher _refreshTokenHasher;
    private readonly AuthTokenLifetimeOptions _lifetimes;
    private readonly AuthLockoutOptions _lockout;

    public LoginCommandHandler(
        IAppDbContext context, IClock clock,
        IPasswordHasher passwordHasher,
        IJwtService jwtService,
        IRefreshTokenHasher refreshTokenHasher,
        IOptions<AuthTokenLifetimeOptions> lifetimeOptions,
        IOptions<AuthLockoutOptions> lockoutOptions,
        ITransactionLock transactionLock)
    {
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
        _context = context;
        _clock = clock;
        _passwordHasher = passwordHasher;
        _jwtService = jwtService;
        _refreshTokenHasher = refreshTokenHasher;
        _lifetimes = lifetimeOptions.Value;
        _lockout = lockoutOptions.Value;
    }

    public async Task<AuthResponseDto> Handle(LoginCommand request, CancellationToken cancellationToken)
    {
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var now = _clock.UtcNow;

        // 1. Read-only lookup and CPU-bound BCrypt verification OUTSIDE the DB transaction
        // so PostgreSQL row locks are never held for ~250ms while hashing passwords.
        var snapshot = await _context.Users
            .AsNoTracking()
            .Where(u => u.Email.ToLower() == normalizedEmail)
            .Select(u => new { u.Id, u.PasswordHash, u.LockoutEndAt })
            .FirstOrDefaultAsync(cancellationToken);

        if (snapshot == null || (snapshot.LockoutEndAt.HasValue && snapshot.LockoutEndAt.Value > now))
        {
            _passwordHasher.VerifyPassword(request.Password, DummyPasswordHash);
            throw new UnauthorizedException("Invalid email or password.");
        }

        var isPasswordValid = _passwordHasher.VerifyPassword(request.Password, snapshot.PasswordHash);

        // 2. Short critical section: lock the user row only for lockout accounting / token persistence.
        await using var transaction = await _transactionLock.BeginTransactionAsync(_context, cancellationToken);

        await _transactionLock.LockRowAsync(
            _context,
            $"SELECT 1 FROM \"Users\" WHERE \"Id\" = {snapshot.Id} FOR UPDATE",
            cancellationToken);

        var user = await _context.Users
            .Include(u => u.TutorProfile)
            .Include(u => u.StudentProfile)
            .FirstOrDefaultAsync(u => u.Id == snapshot.Id, cancellationToken);

        now = _clock.UtcNow;

        if (user == null || user.IsLockedOut(now))
        {
            throw new UnauthorizedException("Invalid email or password.");
        }

        // Re-verify if password changed concurrently while hashing outside the lock.
        if (!string.Equals(user.PasswordHash, snapshot.PasswordHash, StringComparison.Ordinal))
        {
            isPasswordValid = _passwordHasher.VerifyPassword(request.Password, user.PasswordHash);
        }

        if (!isPasswordValid)
        {
            user.RegisterFailedLogin(now, _lockout.MaxFailedAttempts, TimeSpan.FromMinutes(_lockout.LockoutMinutes));

            // Persist BEFORE throwing: otherwise the failed attempt is silently lost
            // and the lockout threshold could never be reached.
            await _context.SaveChangesAsync(cancellationToken);
            if (transaction != null)
                await transaction.CommitAsync(cancellationToken);

            throw new UnauthorizedException("Invalid email or password.");
        }

        if (user.Status == AccountStatus.Suspended)
        {
            throw new UnauthorizedException("Your account has been suspended. Please contact support.");
        }

        if (user.Status == AccountStatus.Banned)
        {
            throw new UnauthorizedException("Your account has been banned.");
        }

        // Successful authentication clears the brute-force counters. It is
        // persisted by the same SaveChangesAsync that stores the new refresh token.
        if (user.AccessFailedCount > 0 || user.LockoutEndAt.HasValue)
        {
            user.ResetFailedLogin();
        }

        Guid? tutorProfileId = user.TutorProfile?.Id;
        Guid? studentProfileId = user.StudentProfile?.Id;

        var accessToken = _jwtService.GenerateAccessToken(user, tutorProfileId, studentProfileId);
        var rawRefreshToken = _jwtService.GenerateRefreshToken();

        var refreshTokenEntity = new RefreshTokenEntity
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = _refreshTokenHasher.Hash(rawRefreshToken),
            ExpiresAt = _clock.UtcNow.AddDays(_lifetimes.RefreshTokenExpirationDays),
            CreatedAt = _clock.UtcNow
        };

        _context.RefreshTokens.Add(refreshTokenEntity);
        await _context.SaveChangesAsync(cancellationToken);
        if (transaction != null)
            await transaction.CommitAsync(cancellationToken);

        var idProfile = user.Role == UserRole.Tutor ? tutorProfileId : studentProfileId;
        var userDto = new UserDto(
            user.Id,
            user.Email,
            user.FullName,
            user.Phone,
            user.Role.ToString(),
            user.AvatarUrl,
            idProfile
        );

        return new AuthResponseDto(
            AccessToken: accessToken,
            RefreshToken: rawRefreshToken,
            TokenType: "Bearer",
            ExpiresIn: _lifetimes.AccessTokenExpirationMinutes * 60,
            User: userDto
        );
    }
}
