using System.Security.Cryptography;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Features.Auth.Common;
using TutorHub.Application.Features.Auth.DTOs;
using TutorHub.Domain.Enums;
using TutorHub.Application.Features.Notifications;

namespace TutorHub.Application.Features.Auth.GoogleLogin;

using TutorHub.Domain.Entities;

public sealed class GoogleLoginCommandHandler : IRequestHandler<GoogleLoginCommand, AuthResponseDto>
{
    private readonly NotificationService _notifications;
    public const string AccountLinkRequiredCode = "ACCOUNT_LINK_REQUIRED";
    public const string RegistrationRequiredCode = "GOOGLE_REGISTRATION_REQUIRED";

    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IPasswordHasher _passwordHasher;
    private readonly AuthSessionService _authSessionService;
    private readonly IGoogleTokenVerifier _googleTokenVerifier;
    private readonly ILoginLockoutStore _lockoutStore;

    public GoogleLoginCommandHandler(
        NotificationService notifications,
        IAppDbContext context,
        IClock clock,
        IPasswordHasher passwordHasher,
        AuthSessionService authSessionService,
        IGoogleTokenVerifier googleTokenVerifier,
        ILoginLockoutStore lockoutStore)
    {
        _notifications = notifications;
        _context = context;
        _clock = clock;
        _passwordHasher = passwordHasher;
        _authSessionService = authSessionService;
        _googleTokenVerifier = googleTokenVerifier;
        _lockoutStore = lockoutStore;
    }

    public async Task<AuthResponseDto> Handle(GoogleLoginCommand request, CancellationToken cancellationToken)
    {
        var identity = await _googleTokenVerifier.VerifyAsync(request.IdToken, cancellationToken);
        var now = _clock.UtcNow;

        // 1. Primary identity lookup by durable Google subject (sub)
        var externalLogin = await _context.ExternalLogins
            .FirstOrDefaultAsync(
                l => l.Provider == ExternalAuthProvider.Google && l.ProviderUserId == identity.Subject,
                cancellationToken);

        User user;
        Notification? welcome = null;

        if (externalLogin is not null)
        {
            user = await _context.Users
                .Include(u => u.TutorProfile)
                .Include(u => u.StudentProfile)
                .FirstOrDefaultAsync(u => u.Id == externalLogin.UserId, cancellationToken)
                ?? throw new UnauthorizedException("The account linked to this Google sign-in no longer exists.");

            await EnsureAccountCanSignInAsync(user, now, cancellationToken);
            externalLogin.LastLoginAt = now;
        }
        else
        {
            // 2. Never auto-link by email alone: an existing local account must prove ownership first.
            var existingByEmail = await _context.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Email.ToLower() == identity.Email, cancellationToken);

            if (existingByEmail is not null)
            {
                if (existingByEmail.Role == UserRole.Admin)
                {
                    throw new ForbiddenException("Tài khoản quản trị viên không hỗ trợ đăng nhập hoặc liên kết Google.");
                }

                if (existingByEmail.Status == AccountStatus.Suspended)
                {
                    throw new UnauthorizedException("Your account has been suspended. Please contact support.");
                }

                if (existingByEmail.Status == AccountStatus.Banned)
                {
                    throw new UnauthorizedException("Your account has been banned.");
                }

                throw new ConflictException(
                    $"{AccountLinkRequiredCode}: Email này đã được đăng ký tài khoản TutorHub. Vui lòng nhập mật khẩu hiện có để xác minh và liên kết với Google.");
            }

            // 3. First-time Google sign-in requires an explicit role selection (Student or Tutor).
            // Login requests without a role must not silently create a Student account.
            if (string.IsNullOrWhiteSpace(request.Role))
            {
                throw new ConflictException(
                    $"{RegistrationRequiredCode}: Tài khoản Google này chưa có trên TutorHub. Vui lòng chọn vai trò và đồng ý điều khoản để hoàn tất đăng ký.");
            }

            // Non-nullable PasswordHash is filled with an unguessable 48-byte CSPRNG hash
            // (64 base64 ASCII chars <= 72 BCrypt bytes); password login stays unusable
            // until the user explicitly sets a password via Reset Password.
            var requestedRole = ResolveRegistrationRole(request.Role);
            var placeholderPasswordHash = _passwordHasher.HashPassword(
                Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)));
            var fullName = string.IsNullOrWhiteSpace(identity.FullName)
                ? identity.Email
                : identity.FullName;

            (user, welcome) = AuthAccountInitializer.StageAccount(
                _context,
                identity.Email,
                passwordHash: placeholderPasswordHash,
                fullName: fullName,
                role: requestedRole,
                now: now,
                avatarUrl: identity.AvatarUrl);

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

        var response = _authSessionService.CreateSession(user, now);

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(
            DbUpdateExceptionExtensions.ExternalLoginsProviderUserIndex,
            DbUpdateExceptionExtensions.UsersNormalizedEmailIndex,
            DbUpdateExceptionExtensions.UsersEmailIndex))
        {
            throw new ConflictException("Tài khoản Google hoặc email này vừa được đăng ký. Vui lòng thử đăng nhập lại.");
        }

        await _lockoutStore.ResetAsync(user.Id, cancellationToken);

        if (welcome != null)
            await _notifications.SendAccountEmailAsync(user, welcome, cancellationToken);

        return response;
    }

    private async Task EnsureAccountCanSignInAsync(User user, DateTime now, CancellationToken cancellationToken)
    {
        if (user.Role == UserRole.Admin)
        {
            throw new ForbiddenException("Tài khoản quản trị viên không hỗ trợ đăng nhập Google.");
        }

        if (user.Status == AccountStatus.Suspended)
        {
            throw new UnauthorizedException("Your account has been suspended. Please contact support.");
        }

        if (user.Status == AccountStatus.Banned)
        {
            throw new UnauthorizedException("Your account has been banned.");
        }

        var lockoutState = await _lockoutStore.GetStateAsync(user.Id, cancellationToken);
        if (lockoutState.IsLockedOut(now))
        {
            throw new UnauthorizedException("This account is temporarily locked. Please try again later.");
        }
    }

    private static UserRole ResolveRegistrationRole(string role)
    {
        if (string.Equals(role.Trim(), nameof(UserRole.Tutor), StringComparison.OrdinalIgnoreCase))
        {
            return UserRole.Tutor;
        }

        if (string.Equals(role.Trim(), nameof(UserRole.Student), StringComparison.OrdinalIgnoreCase))
        {
            return UserRole.Student;
        }

        throw new BadRequestException("Role must be Student or Tutor.");
    }
}
