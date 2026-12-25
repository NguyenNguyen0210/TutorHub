using Microsoft.Extensions.Options;
using TutorHub.Application.Features.Auth.DTOs;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Auth.Common;

/// <summary>
/// Issues access and refresh tokens for an authenticated user, stages the hashed
/// refresh token on the scoped <see cref="IAppDbContext"/>, and maps <see cref="AuthResponseDto"/>.
/// Callers remain responsible for <c>SaveChangesAsync</c> and transaction commits.
/// </summary>
public sealed class AuthSessionService
{
    private readonly IAppDbContext _context;
    private readonly IJwtService _jwtService;
    private readonly IRefreshTokenHasher _refreshTokenHasher;
    private readonly AuthTokenLifetimeOptions _lifetimes;

    public AuthSessionService(
        IAppDbContext context,
        IJwtService jwtService,
        IRefreshTokenHasher refreshTokenHasher,
        IOptions<AuthTokenLifetimeOptions> lifetimeOptions)
    {
        _context = context;
        _jwtService = jwtService;
        _refreshTokenHasher = refreshTokenHasher;
        _lifetimes = lifetimeOptions.Value;
    }

    public AuthResponseDto CreateSession(User user, DateTime now)
    {
        var tutorProfileId = user.TutorProfile?.Id;
        var studentProfileId = user.StudentProfile?.Id;

        var accessToken = _jwtService.GenerateAccessToken(user, tutorProfileId, studentProfileId);
        var rawRefreshToken = _jwtService.GenerateRefreshToken();

        _context.RefreshTokens.Add(new Domain.Entities.RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = _refreshTokenHasher.Hash(rawRefreshToken),
            ExpiresAt = now.AddDays(_lifetimes.RefreshTokenExpirationDays),
            CreatedAt = now
        });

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
