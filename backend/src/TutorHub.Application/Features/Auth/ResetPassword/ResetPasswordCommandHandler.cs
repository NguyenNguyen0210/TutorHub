using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Email;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Auth.ResetPassword;

public class ResetPasswordCommandHandler : IRequestHandler<ResetPasswordCommand, bool>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IPasswordResetOtpStore _otpStore;
    private readonly EmailOptions _emailOptions;

    public ResetPasswordCommandHandler(
        IAppDbContext context,
        IClock clock,
        IPasswordHasher passwordHasher,
        IPasswordResetOtpStore otpStore,
        IOptions<EmailOptions>? emailOptions = null)
    {
        _context = context;
        _clock = clock;
        _passwordHasher = passwordHasher;
        _otpStore = otpStore;
        _emailOptions = emailOptions?.Value ?? new EmailOptions { SiteUrl = "http://localhost:5173" };
    }

    public async Task<bool> Handle(ResetPasswordCommand request, CancellationToken cancellationToken)
    {
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();

        // 1. Validate & consume reset token in Redis
        var isValidToken = await _otpStore.ValidateAndConsumeResetTokenAsync(normalizedEmail, request.ResetToken, cancellationToken);
        if (!isValidToken)
        {
            throw new BadRequestException("Phiên đặt lại mật khẩu đã hết hạn hoặc không hợp lệ. Vui lòng gửi lại mã OTP từ đầu.");
        }

        // 2. Fetch User
        var user = await _context.Users
            .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail, cancellationToken);

        if (user == null)
        {
            throw new BadRequestException("Phiên đặt lại mật khẩu đã hết hạn hoặc không hợp lệ. Vui lòng gửi lại mã OTP từ đầu.");
        }

        if (user.Status != AccountStatus.Active)
        {
            throw new ForbiddenException("Tài khoản này hiện chưa thể đặt lại mật khẩu. Vui lòng liên hệ hỗ trợ.");
        }

        // 3. Update password, reset failed-login lockout counters, and invalidate old sessions
        user.PasswordHash = _passwordHasher.HashPassword(request.NewPassword);
        user.TokenVersion++;

        if (user.AccessFailedCount > 0 || user.LockoutEndAt.HasValue)
        {
            user.ResetFailedLogin();
        }

        // Revoke all existing refresh tokens
        var now = _clock.UtcNow;
        var activeTokens = await _context.RefreshTokens
            .Where(r => r.UserId == user.Id && r.RevokedAt == null && r.ExpiresAt > now)
            .ToListAsync(cancellationToken);

        foreach (var token in activeTokens)
        {
            token.Revoke(now, RevocationReason.PasswordChanged);
        }

        // 4. Record security notification & email delivery
        var securityNotif = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Title = "Cảnh báo bảo mật: Mật khẩu tài khoản đã được đặt lại thành công",
            Message = $"Mật khẩu tài khoản TutorHub ({user.Email}) của bạn vừa được đặt lại qua mã xác thực OTP vào lúc {now:dd/MM/yyyy HH:mm:ss} UTC.",
            Type = "PasswordReset",
            DeepLink = "/settings",
            IsCritical = true,
            DeduplicationKey = $"security:password-reset:{user.Id}:{now.Ticks}",
            CreatedAt = now
        };
        _context.Notifications.Add(securityNotif);

        var emailContent = EmailTemplates.PasswordUpdated(user.FullName, user.Email, now, isReset: true, _emailOptions.NormalizedSiteUrl);
        var securityEmail = new EmailDelivery
        {
            Id = Guid.NewGuid(),
            NotificationId = securityNotif.Id,
            Notification = securityNotif,
            UserId = user.Id,
            ToEmail = user.Email,
            Subject = emailContent.Subject,
            Body = emailContent.Html,
            Status = EmailDeliveryStatus.Pending,
            CreatedAt = now
        };
        _context.EmailDeliveries.Add(securityEmail);

        await _context.SaveChangesAsync(cancellationToken);

        return true;
    }
}
