using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorHub.Application.Features.Auth.Common;
using TutorHub.Application.Features.Auth.DTOs;
using TutorHub.Application.Options;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Auth.Login;

public class LoginCommandHandler : IRequestHandler<LoginCommand, AuthResponseDto>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IPasswordHasher _passwordHasher;
    private readonly AuthSessionService _authSessionService;
    private readonly ILoginLockoutStore _lockoutStore;
    private readonly AuthLockoutOptions _lockout;

    public LoginCommandHandler(
        IAppDbContext context,
        IClock clock,
        IPasswordHasher passwordHasher,
        AuthSessionService authSessionService,
        ILoginLockoutStore lockoutStore,
        IOptions<AuthLockoutOptions> lockoutOptions)
    {
        _context = context;
        _clock = clock;
        _passwordHasher = passwordHasher;
        _authSessionService = authSessionService;
        _lockoutStore = lockoutStore;
        _lockout = lockoutOptions.Value;
    }

    public async Task<AuthResponseDto> Handle(LoginCommand request, CancellationToken cancellationToken)
    {
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var now = _clock.UtcNow;

        var user = await _context.Users
            .Include(u => u.TutorProfile)
            .Include(u => u.StudentProfile)
            .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail, cancellationToken);

        if (user is null)
        {
            throw new UnauthorizedException("Invalid email or password.");
        }

        var lockoutState = await _lockoutStore.GetStateAsync(user.Id, cancellationToken);
        if (lockoutState.IsLockedOut(now))
        {
            throw new UnauthorizedException("Invalid email or password.");
        }

        if (!_passwordHasher.VerifyPassword(request.Password, user.PasswordHash))
        {
            await _lockoutStore.RecordFailureAsync(
                user.Id,
                _lockout.MaxFailedAttempts,
                TimeSpan.FromMinutes(_lockout.LockoutMinutes),
                cancellationToken);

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

        var response = _authSessionService.CreateSession(user, now);

        await _context.SaveChangesAsync(cancellationToken);
        await _lockoutStore.ResetAsync(user.Id, cancellationToken);

        return response;
    }
}
