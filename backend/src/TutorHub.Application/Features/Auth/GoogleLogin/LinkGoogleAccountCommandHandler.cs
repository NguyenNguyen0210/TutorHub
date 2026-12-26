using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorHub.Application.Features.Auth.Common;
using TutorHub.Application.Features.Auth.DTOs;
using TutorHub.Application.Options;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Auth.GoogleLogin;

using TutorHub.Domain.Entities;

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
    private readonly AuthSessionService _authSessionService;
    private readonly IGoogleTokenVerifier _googleTokenVerifier;
    private readonly ILoginLockoutStore _lockoutStore;
    private readonly AuthLockoutOptions _lockout;

    public LinkGoogleAccountCommandHandler(
        IAppDbContext context,
        IClock clock,
        IPasswordHasher passwordHasher,
        AuthSessionService authSessionService,
        IGoogleTokenVerifier googleTokenVerifier,
        ILoginLockoutStore lockoutStore,
        IOptions<AuthLockoutOptions> lockoutOptions)
    {
        _context = context;
        _clock = clock;
        _passwordHasher = passwordHasher;
        _authSessionService = authSessionService;
        _googleTokenVerifier = googleTokenVerifier;
        _lockoutStore = lockoutStore;
        _lockout = lockoutOptions.Value;
    }

    public async Task<AuthResponseDto> Handle(LinkGoogleAccountCommand request, CancellationToken cancellationToken)
    {
        var identity = await _googleTokenVerifier.VerifyAsync(request.IdToken, cancellationToken);
        var now = _clock.UtcNow;

        var user = await _context.Users
            .Include(u => u.TutorProfile)
            .Include(u => u.StudentProfile)
            .FirstOrDefaultAsync(u => u.Email.ToLower() == identity.Email, cancellationToken);

        if (user is not null && user.Role == UserRole.Admin)
        {
            throw new ForbiddenException("Tài khoản quản trị viên không hỗ trợ liên kết Google.");
        }

        if (user is null)
        {
            throw new UnauthorizedException("Email hoặc mật khẩu không chính xác.");
        }

        var lockoutState = await _lockoutStore.GetStateAsync(user.Id, cancellationToken);
        if (lockoutState.IsLockedOut(now))
        {
            throw new UnauthorizedException("Email hoặc mật khẩu không chính xác.");
        }

        if (!_passwordHasher.VerifyPassword(request.Password, user.PasswordHash))
        {
            await _lockoutStore.RecordFailureAsync(
                user.Id,
                _lockout.MaxFailedAttempts,
                TimeSpan.FromMinutes(_lockout.LockoutMinutes),
                cancellationToken);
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
            _context.ExternalLogins.Add(new ExternalLogin
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                Provider = ExternalAuthProvider.Google,
                ProviderUserId = identity.Subject,
                EmailAtLinkTime = identity.Email,
                CreatedAt = now,
                LastLoginAt = now
            });
        }
        else
        {
            existingLink.LastLoginAt = now;
        }

        var response = _authSessionService.CreateSession(user, now);

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.ExternalLoginsProviderUserIndex))
        {
            throw new ConflictException("Tài khoản Google này đã được liên kết với một tài khoản TutorHub khác.");
        }

        await _lockoutStore.ResetAsync(user.Id, cancellationToken);

        return response;
    }
}
