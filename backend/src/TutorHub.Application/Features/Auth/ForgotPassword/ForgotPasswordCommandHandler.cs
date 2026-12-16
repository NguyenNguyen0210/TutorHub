using System.Security.Cryptography;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Email;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Options;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Auth.ForgotPassword;

public class ForgotPasswordCommandHandler : IRequestHandler<ForgotPasswordCommand, bool>
{
    public static readonly TimeSpan OtpCooldown = TimeSpan.FromSeconds(60);
    public const int MaxOtpRequestsPerHour = 5;
    private static readonly TimeSpan[] SmtpRetryDelays = [TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(750)];

    private readonly IAppDbContext _context;
    private readonly IPasswordResetOtpStore _otpStore;
    private readonly IEmailSender? _emailSender;
    private readonly ILogger<ForgotPasswordCommandHandler> _logger;
    private readonly IClock? _clock;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly EmailOptions _emailOptions;

    public ForgotPasswordCommandHandler(
        IAppDbContext context,
        IPasswordResetOtpStore otpStore,
        ILogger<ForgotPasswordCommandHandler> logger,
        IEmailSender? emailSender = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        IClock? clock = null,
        IOptions<EmailOptions>? emailOptions = null)
    {
        _context = context;
        _otpStore = otpStore;
        _logger = logger;
        _emailSender = emailSender;
        _delayAsync = delayAsync ?? Task.Delay;
        _clock = clock;
        _emailOptions = emailOptions?.Value ?? new EmailOptions { SiteUrl = "http://localhost:5173" };
    }

    public async Task<bool> Handle(ForgotPasswordCommand request, CancellationToken cancellationToken)
    {
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();

        // Apply per-email cooldown and hourly cap BEFORE account lookup so registered,
        // unregistered, and inactive emails behave identically (prevents enumeration & flooding).
        var allowed = await _otpStore.TryAcquireOtpCooldownAsync(
            normalizedEmail,
            OtpCooldown,
            MaxOtpRequestsPerHour,
            cancellationToken);

        if (!allowed)
        {
            throw new TooManyRequestsException(
                "Bạn vừa yêu cầu mã xác nhận gần đây. Vui lòng đợi trước khi thử lại.");
        }

        var user = await _context.Users
            .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail, cancellationToken);

        // Return a uniform success response regardless of whether the email exists or is active
        // so this endpoint cannot be used to enumerate accounts or account states.
        if (user == null || user.Status != AccountStatus.Active)
        {
            _logger.LogDebug(
                "Password reset request ignored because account is missing or not active (AccountFound={AccountFound})",
                user != null);
            return true;
        }

        // Generate cryptographically secure 6-digit OTP
        var otp = RandomNumberGenerator.GetInt32(100000, 1000000).ToString("D6");

        // Save HMAC-protected OTP to Redis with 5 minutes TTL (OTPs are never logged)
        await _otpStore.SetOtpAsync(normalizedEmail, otp, TimeSpan.FromMinutes(5), cancellationToken);

        if (_emailSender != null)
        {
            var emailContent = EmailTemplates.PasswordResetCode(user.FullName, otp, _emailOptions.NormalizedSiteUrl);
            await SendOtpEmailWithRetryAsync(user.Id, user.Email, emailContent.Subject, emailContent.Html, cancellationToken);
        }

        return true;
    }

    private async Task SendOtpEmailWithRetryAsync(
        Guid userId,
        string toEmail,
        string subject,
        string body,
        CancellationToken cancellationToken)
    {
        var ticks = (_clock?.UtcNow ?? DateTime.UtcNow).Ticks;
        var correlationId = $"otp:reset-password:{userId}:{ticks}";
        var maxAttempts = SmtpRetryDelays.Length + 1;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                await _emailSender!.SendEmailAsync(toEmail, subject, body, correlationId, cancellationToken);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < maxAttempts)
            {
                _logger.LogWarning(
                    ex,
                    "Transient SMTP failure sending password reset OTP for UserId={UserId} (Attempt {Attempt}/{MaxAttempts}); retrying.",
                    userId,
                    attempt,
                    maxAttempts);
                await _delayAsync(SmtpRetryDelays[attempt - 1], cancellationToken);
            }
            catch (Exception ex)
            {
                // Keep HTTP response neutral so SMTP outages never leak whether an email is registered.
                _logger.LogError(
                    ex,
                    "Failed to send password reset OTP for UserId={UserId} after {MaxAttempts} attempts.",
                    userId,
                    maxAttempts);
            }
        }
    }
}
