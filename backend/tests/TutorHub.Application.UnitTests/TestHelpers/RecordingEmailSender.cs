using TutorHub.Application.Abstractions.Persistence;
using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Options;

namespace TutorHub.Application.UnitTests.TestHelpers;

public sealed class RecordingEmailSender : IEmailSender
{
    public record SentEmail(string ToEmail, string Subject, string Body, string? CorrelationId);
    public ConcurrentQueue<SentEmail> Sent { get; } = new();

    public Task SendEmailAsync(string toEmail, string subject, string body, string? correlationId = null,
        CancellationToken cancellationToken = default)
    {
        Sent.Enqueue(new(toEmail, subject, body, correlationId));
        return Task.CompletedTask;
    }

    public NotificationService CreateService(IAppDbContext dbContext) => new(dbContext, this, StubClock.Instance,
        Microsoft.Extensions.Options.Options.Create(new EmailOptions { SiteUrl = "https://test.tutorhub.local" }),
        NullLogger<NotificationService>.Instance);
}
