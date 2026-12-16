using System.Security.Cryptography;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Email;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Auth.DTOs;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using ExternalLoginEntity = TutorHub.Domain.Entities.ExternalLogin;
using RefreshTokenEntity = TutorHub.Domain.Entities.RefreshToken;

namespace TutorHub.Application.Features.Auth.GoogleLogin;

public sealed class GoogleLoginCommandHandler : IRequestHandler<GoogleLoginCommand, AuthResponseDto>
{
    public const string AccountLinkRequiredCode = "ACCOUNT_LINK_REQUIRED";

    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IJwtService _jwtService;
    private readonly IRefreshTokenHasher _refreshTokenHasher;
    private readonly IGoogleTokenVerifier _googleTokenVerifier;
    private readonly AuthTokenLifetimeOptions _lifetimes;
    private readonly EmailOptions _emailOptions;

    public GoogleLoginCommandHandler(
        IAppDbContext context,
        IClock clock,
        IPasswordHasher passwordHasher,
        IJwtService jwtService,
        IRefreshTokenHasher refreshTokenHasher,
        IGoogleTokenVerifier googleTokenVerifier,
        IOptions<AuthTokenLifetimeOptions> lifetimeOptions,
        IOptions<EmailOptions>? emailOptions = null)
    {
        _context = context;
        _clock = clock;
        _passwordHasher = passwordHasher;
        _jwtService = jwtService;
        _refreshTokenHasher = refreshTokenHasher;
        _googleTokenVerifier = googleTokenVerifier;
        _lifetimes = lifetimeOptions.Value;
        _emailOptions = emailOptions?.Value ?? new EmailOptions { SiteUrl = "http://localhost:5173" };
    }

    public async Task<AuthResponseDto> Handle(GoogleLoginCommand request, CancellationToken cancellationToken)
    {
        var identity = await _googleTokenVerifier.VerifyAsync(request.IdToken, cancellationToken);
        if (!identity.EmailVerified)
        {
            throw new UnauthorizedException(
                "Google has not verified the email address on this account, so TutorHub cannot sign you in.");
        }

        var normalizedEmail = identity.Email.Trim().ToLowerInvariant();
        var now = _clock.UtcNow;

        // 1. Primary identity lookup by durable Google subject (sub)
        var externalLogin = await _context.ExternalLogins
            .FirstOrDefaultAsync(
                l => l.Provider == ExternalAuthProvider.Google && l.ProviderUserId == identity.Subject,
                cancellationToken);

        User user;

        if (externalLogin is not null)
        {
            user = await _context.Users
                .Include(u => u.TutorProfile)
                .Include(u => u.StudentProfile)
                .FirstOrDefaultAsync(u => u.Id == externalLogin.UserId, cancellationToken)
                ?? throw new UnauthorizedException("The account linked to this Google sign-in no longer exists.");

            EnsureAccountCanSignIn(user, now);
            externalLogin.LastLoginAt = now;
        }
        else
        {
            // 2. Never auto-link by email alone: an existing local account must prove ownership first.
            var existingByEmail = await _context.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail, cancellationToken);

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

            // 3. First-time Google sign-in: create Student (default) or Tutor account.
            var requestedRole = ResolveRegistrationRole(request.Role);
            user = CreateNewGoogleUser(identity, normalizedEmail, requestedRole, now);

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

            EnqueueWelcomeNotification(user, now);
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
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(
            DbUpdateExceptionExtensions.ExternalLoginsProviderUserIndex,
            DbUpdateExceptionExtensions.UsersNormalizedEmailIndex,
            DbUpdateExceptionExtensions.UsersEmailIndex))
        {
            throw new ConflictException("Tài khoản Google hoặc email này vừa được đăng ký. Vui lòng thử đăng nhập lại.");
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

    private static void EnsureAccountCanSignIn(User user, DateTime now)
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

        if (user.IsLockedOut(now))
        {
            throw new UnauthorizedException("This account is temporarily locked. Please try again later.");
        }
    }

    private static UserRole ResolveRegistrationRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            return UserRole.Student;
        }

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

    private User CreateNewGoogleUser(GoogleUserIdentity identity, string normalizedEmail, UserRole role, DateTime now)
    {
        var userId = Guid.NewGuid();
        var user = new User
        {
            Id = userId,
            Email = normalizedEmail,
            // Non-nullable PasswordHash filled with an unguessable 48-byte CSPRNG hash
            // (64 base64 ASCII chars <= 72 BCrypt bytes). Password login stays unusable
            // until the user explicitly sets a password via Reset Password.
            PasswordHash = _passwordHasher.HashPassword(Convert.ToBase64String(RandomNumberGenerator.GetBytes(48))),
            FullName = string.IsNullOrWhiteSpace(identity.FullName) ? normalizedEmail : identity.FullName.Trim(),
            AvatarUrl = identity.AvatarUrl,
            Phone = null,
            Role = role,
            Status = AccountStatus.Active,
            CreatedAt = now
        };

        if (role == UserRole.Student)
        {
            var studentProfile = new StudentProfile
            {
                Id = Guid.NewGuid(),
                UserId = userId
            };
            user.StudentProfile = studentProfile;
            _context.StudentProfiles.Add(studentProfile);
            _context.Wallets.Add(new Wallet
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                StudentProfileId = studentProfile.Id,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        // For Tutor role: do NOT create TutorProfile or Wallet here — mirrors RegisterCommandHandler
        // so the user proceeds through SubmitTutorApplication and Admin approval.
        _context.Users.Add(user);
        return user;
    }

    private void EnqueueWelcomeNotification(User user, DateTime now)
    {
        var welcomeNotif = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Title = "Chào mừng bạn đến với TutorHub — Đăng ký tài khoản thành công",
            Message = $"Xin chào {user.FullName}! Tài khoản của bạn đã được khởi tạo thành công trên TutorHub với vai trò {user.Role}.",
            Type = "Welcome",
            DeepLink = "/auth/login",
            IsCritical = true,
            DeduplicationKey = $"account:welcome:{user.Id}",
            CreatedAt = now
        };
        _context.Notifications?.Add(welcomeNotif);

        var emailContent = EmailTemplates.Welcome(user.FullName, user.Email, user.Role, now, _emailOptions.NormalizedSiteUrl);
        _context.EmailDeliveries?.Add(new EmailDelivery
        {
            Id = Guid.NewGuid(),
            NotificationId = welcomeNotif.Id,
            Notification = welcomeNotif,
            UserId = user.Id,
            ToEmail = user.Email,
            Subject = emailContent.Subject,
            Body = emailContent.Html,
            Status = EmailDeliveryStatus.Pending,
            CreatedAt = now
        });
    }
}
