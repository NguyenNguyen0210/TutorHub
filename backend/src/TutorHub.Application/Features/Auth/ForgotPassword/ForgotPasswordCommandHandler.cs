using System.Security.Cryptography;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Common.Email;
using TutorHub.Application.Options;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Auth.ForgotPassword;

public class ForgotPasswordCommandHandler : IRequestHandler<ForgotPasswordCommand, bool>
{
    public static readonly TimeSpan OtpCooldown = TimeSpan.FromSeconds(60);
    public const int MaxOtpRequestsPerHour = 5;

    private readonly IAppDbContext _context;
    private readonly IPasswordResetOtpStore _otpStore;
    private readonly IEmailSender _emailSender;
    private readonly IClock _clock;
    private readonly EmailOptions _emailOptions;
    private readonly ILogger<ForgotPasswordCommandHandler> _logger;

    public ForgotPasswordCommandHandler(
        IAppDbContext context,
        IPasswordResetOtpStore otpStore,
        IEmailSender emailSender,
        IClock clock,
        IOptions<EmailOptions> emailOptions,
        ILogger<ForgotPasswordCommandHandler> logger)
    {
        _context = context;
        _otpStore = otpStore;
        _emailSender = emailSender;
        _clock = clock;
        _emailOptions = emailOptions.Value;
        _logger = logger;
    }

    public async Task<bool> Handle(ForgotPasswordCommand request, CancellationToken cancellationToken)
    {
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();

        // Enforce cooldown and hourly cap BEFORE account lookup so registered,
        // unregistered, and inactive emails behave identically.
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
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail, cancellationToken);

        // Return a uniform success response regardless of whether the email exists or is active.
        if (user is null || user.Status != AccountStatus.Active)
        {
            _logger.LogDebug(
                "Password reset request ignored because account is missing or not active (AccountFound={AccountFound})",
                user is not null);
            return true;
        }

        var otp = RandomNumberGenerator.GetInt32(100000, 1000000).ToString("D6");
        await _otpStore.SetOtpAsync(normalizedEmail, otp, TimeSpan.FromMinutes(5), cancellationToken);

        var emailContent = EmailTemplates.PasswordResetCode(user.FullName, otp, _emailOptions.NormalizedSiteUrl);
        var correlationId = $"otp:reset-password:{user.Id}:{_clock.UtcNow.Ticks}";

        try
        {
            await _emailSender.SendEmailAsync(user.Email, emailContent.Subject, emailContent.Html, correlationId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Keep HTTP response neutral so SMTP outages never leak whether an email is registered.
            _logger.LogError(ex, "Failed to send password reset OTP for UserId={UserId}.", user.Id);
        }

        return true;
    }
}
