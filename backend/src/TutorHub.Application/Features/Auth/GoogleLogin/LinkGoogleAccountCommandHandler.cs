using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Auth.DTOs;
using TutorHub.Application.Features.Auth.Login;
using TutorHub.Application.Options;
using TutorHub.Domain.Enums;
using ExternalLoginEntity = TutorHub.Domain.Entities.ExternalLogin;
using RefreshTokenEntity = TutorHub.Domain.Entities.RefreshToken;

namespace TutorHub.Application.Features.Auth.GoogleLogin;

/// <summary>
/// Links a verified Google identity (<c>sub</c>) to an existing local TutorHub account
/// ONLY after verifying ownership via the existing TutorHub password. Never modifies the
/// existing password and never links Admin accounts.
/// </summary>
public sealed class LinkGoogleAccountCommandHandler : IRequestHandler<LinkGoogleAccountCommand, AuthResponseDto>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IJwtService _jwtService;
    private readonly IRefreshTokenHasher _refreshTokenHasher;
    private readonly IGoogleTokenVerifier _googleTokenVerifier;
    private readonly AuthTokenLifetimeOptions _lifetimes;
    private readonly AuthLockoutOptions _lockout;
    private readonly ITransactionLock _transactionLock;

    public LinkGoogleAccountCommandHandler(
        IAppDbContext context,
        IClock clock,
        IPasswordHasher passwordHasher,
        IJwtService jwtService,
        IRefreshTokenHasher refreshTokenHasher,
        IGoogleTokenVerifier googleTokenVerifier,
        IOptions<AuthTokenLifetimeOptions> lifetimeOptions,
        IOptions<AuthLockoutOptions> lockoutOptions,
        ITransactionLock transactionLock)
    {
        _context = context;
        _clock = clock;
        _passwordHasher = passwordHasher;
        _jwtService = jwtService;
        _refreshTokenHasher = refreshTokenHasher;
        _googleTokenVerifier = googleTokenVerifier;
        _lifetimes = lifetimeOptions.Value;
        _lockout = lockoutOptions.Value;
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
    }

    public async Task<AuthResponseDto> Handle(LinkGoogleAccountCommand request, CancellationToken cancellationToken)
    {
        var identity = await _googleTokenVerifier.VerifyAsync(request.IdToken, cancellationToken);
        if (!identity.EmailVerified)
        {
            throw new UnauthorizedException(
                "Google has not verified the email address on this account, so TutorHub cannot link it.");
        }

        var normalizedEmail = identity.Email.Trim().ToLowerInvariant();
        var now = _clock.UtcNow;

        // 1. Read-only lookup and BCrypt verification outside the DB transaction.
        var snapshot = await _context.Users
            .AsNoTracking()
            .Where(u => u.Email.ToLower() == normalizedEmail)
            .Select(u => new { u.Id, u.PasswordHash, u.LockoutEndAt, u.Role })
            .FirstOrDefaultAsync(cancellationToken);

        if (snapshot is not null && snapshot.Role == UserRole.Admin)
        {
            throw new ForbiddenException("Tài khoản quản trị viên không hỗ trợ liên kết Google.");
        }

        if (snapshot == null || (snapshot.LockoutEndAt.HasValue && snapshot.LockoutEndAt.Value > now))
        {
            _passwordHasher.VerifyPassword(request.Password, LoginCommandHandler.DummyPasswordHash);
            throw new UnauthorizedException("Email hoặc mật khẩu không chính xác.");
        }

        var isPasswordValid = _passwordHasher.VerifyPassword(request.Password, snapshot.PasswordHash);

        // 2. Short critical section: row-lock the user for lockout accounting + linking.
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
            throw new UnauthorizedException("Email hoặc mật khẩu không chính xác.");
        }

        if (user.Role == UserRole.Admin)
        {
            throw new ForbiddenException("Tài khoản quản trị viên không hỗ trợ liên kết Google.");
        }

        if (!string.Equals(user.PasswordHash, snapshot.PasswordHash, StringComparison.Ordinal))
        {
            isPasswordValid = _passwordHasher.VerifyPassword(request.Password, user.PasswordHash);
        }

        if (!isPasswordValid)
        {
            user.RegisterFailedLogin(now, _lockout.MaxFailedAttempts, TimeSpan.FromMinutes(_lockout.LockoutMinutes));
            await _context.SaveChangesAsync(cancellationToken);
            if (transaction != null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            throw new UnauthorizedException("Mật khẩu không chính xác. Vui lòng thử lại.");
        }

        if (user.Status == AccountStatus.Suspended)
        {
            throw new UnauthorizedException("Your account has been suspended. Please contact support.");
        }

        if (user.Status == AccountStatus.Banned)
        {
            throw new UnauthorizedException("Your account has been banned.");
        }

        // Check if this Google sub is already linked to another user.
        var existingLink = await _context.ExternalLogins
            .FirstOrDefaultAsync(
                l => l.Provider == ExternalAuthProvider.Google && l.ProviderUserId == identity.Subject,
                cancellationToken);

        if (existingLink is not null && existingLink.UserId != user.Id)
        {
            throw new ConflictException("Tài khoản Google này đã được liên kết với một tài khoản TutorHub khác.");
        }

        if (existingLink is null)
        {
            _context.ExternalLogins.Add(new ExternalLoginEntity
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                Provider = ExternalAuthProvider.Google,
                ProviderUserId = identity.Subject,
                EmailAtLinkTime = normalizedEmail,
                CreatedAt = now,
                LastLoginAt = now
            });
        }
        else
        {
            existingLink.LastLoginAt = now;
        }

        if (user.AccessFailedCount > 0 || user.LockoutEndAt.HasValue)
        {
            user.ResetFailedLogin();
        }

        var tutorProfileId = user.TutorProfile?.Id;
        var studentProfileId = user.StudentProfile?.Id;

        var accessToken = _jwtService.GenerateAccessToken(user, tutorProfileId, studentProfileId);
        var rawRefreshToken = _jwtService.GenerateRefreshToken();

        _context.RefreshTokens.Add(new RefreshTokenEntity
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = _refreshTokenHasher.Hash(rawRefreshToken),
            ExpiresAt = now.AddDays(_lifetimes.RefreshTokenExpirationDays),
            CreatedAt = now
        });

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
            if (transaction != null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.ExternalLoginsProviderUserIndex))
        {
            if (transaction != null)
            {
                await transaction.RollbackAsync(cancellationToken);
            }

            throw new ConflictException("Tài khoản Google này đã được liên kết với một tài khoản TutorHub khác.");
        }

        var idProfile = user.Role == UserRole.Tutor ? tutorProfileId : studentProfileId;
        var userDto = new UserDto(
            user.Id,
            user.Email,
            user.FullName,
            user.Phone,
            user.Role.ToString(),
            user.AvatarUrl,
            idProfile);

        return new AuthResponseDto(
            AccessToken: accessToken,
            RefreshToken: rawRefreshToken,
            TokenType: "Bearer",
            ExpiresIn: _lifetimes.AccessTokenExpirationMinutes * 60,
            User: userDto);
    }
}
