using TutorHub.Application.Common.Email;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;

namespace TutorHub.Application.Features.Auth.ChangePassword;

public class ChangePasswordCommandHandler : IRequestHandler<ChangePasswordCommand, bool>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ICurrentUserService _currentUserService;
    private readonly TutorHub.Application.Options.EmailOptions _emailOptions;

    public ChangePasswordCommandHandler(
        IAppDbContext context, IClock clock,
        IPasswordHasher passwordHasher, ICurrentUserService currentUserService,
        Microsoft.Extensions.Options.IOptions<TutorHub.Application.Options.EmailOptions>? emailOptions = null)
    {
        _context = context;
        _clock = clock;
        _passwordHasher = passwordHasher;
        _currentUserService = currentUserService;
        _emailOptions = emailOptions?.Value ?? new TutorHub.Application.Options.EmailOptions { SiteUrl = "http://localhost:5173" };
    }

    public async Task<bool> Handle(ChangePasswordCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var user = await _context.Users
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

        if (user == null)
        {
            throw new NotFoundException("User not found.");
        }

        if (!_passwordHasher.VerifyPassword(request.CurrentPassword, user.PasswordHash))
        {
            throw new UnauthorizedException("Current password is incorrect.");
        }

        user.PasswordHash = _passwordHasher.HashPassword(request.NewPassword);
        user.TokenVersion++;


        // Security best practice: Revoke all active refresh tokens when password changes
        var now = _clock.UtcNow;
        var activeTokens = await _context.RefreshTokens
            .Where(r => r.UserId == user.Id && r.RevokedAt == null && r.ExpiresAt > now)
            .ToListAsync(cancellationToken);

        foreach (var token in activeTokens)
        {
            token.Revoke(now, Domain.Enums.RevocationReason.PasswordChanged);
        }

        // Security notification & email delivery
        var securityNotif = new Domain.Entities.Notification
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Title = "Cảnh báo bảo mật: Mật khẩu tài khoản đã thay đổi",
            Message = $"Mật khẩu tài khoản TutorHub ({user.Email}) của bạn vừa được thay đổi thành công vào lúc {now:dd/MM/yyyy HH:mm:ss} UTC.",
            Type = "PasswordChanged",
            DeepLink = "/settings",
            IsCritical = true,
            DeduplicationKey = $"security:password-changed:{user.Id}:{now.Ticks}",
            CreatedAt = now
        };
        _context.Notifications?.Add(securityNotif);

        var emailContent = EmailTemplates.PasswordUpdated(user.FullName, user.Email, now, isReset: false, _emailOptions.NormalizedSiteUrl);
        var securityEmail = new Domain.Entities.EmailDelivery
        {
            Id = Guid.NewGuid(),
            NotificationId = securityNotif.Id,
            Notification = securityNotif,
            UserId = user.Id,
            ToEmail = user.Email,
            Subject = emailContent.Subject,
            Body = emailContent.Html,
            Status = Domain.Enums.EmailDeliveryStatus.Pending,
            CreatedAt = now
        };
        _context.EmailDeliveries?.Add(securityEmail);

        await _context.SaveChangesAsync(cancellationToken);


        return true;
    }
}
