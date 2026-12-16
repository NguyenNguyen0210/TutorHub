using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Email;

namespace TutorHub.Infrastructure.Email;

/// <summary>
/// Development fallback — logs metadata instead of sending, used only when
/// SMTP is not configured. Never logs email body so OTPs and sensitive links
/// never appear in console/log sinks.
/// </summary>
public class LogOnlyEmailSender : IEmailSender
{
    private readonly ILogger<LogOnlyEmailSender> _logger;

    public LogOnlyEmailSender(ILogger<LogOnlyEmailSender> logger)
    {
        _logger = logger;
    }

    public Task SendEmailAsync(
        string toEmail,
        string subject,
        string body,
        string? correlationId = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "[DEV EMAIL LOG-ONLY] To={ToEmail} | Subject=\"{Subject}\" | CorrelationId={CorrelationId} | BodyLength={BodyLength}",
            toEmail,
            subject,
            correlationId,
            body?.Length ?? 0);

        return Task.CompletedTask;
    }
}
