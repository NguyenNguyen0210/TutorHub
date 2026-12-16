using System.ComponentModel.DataAnnotations;

namespace TutorHub.Infrastructure.Redis;

// Shared Redis configuration for HybridCache L2, password-reset OTP/cooldown state,
// and the SignalR Redis backplane. ConnectionStrings:Redis takes precedence over Redis:ConnectionString.
public sealed class RedisOptions
{
    public const string SectionName = "Redis";

    [Required]
    [MinLength(1)]
    public string ConnectionString { get; set; } = string.Empty;

    public string InstanceName { get; set; } = "tutorhub:";

    public string NormalizedInstancePrefix => string.IsNullOrWhiteSpace(InstanceName)
        ? string.Empty
        : (InstanceName.EndsWith(':') ? InstanceName : $"{InstanceName}:");

    public string SignalRChannelPrefix
    {
        get
        {
            var trimmed = NormalizedInstancePrefix.TrimEnd(':');
            return string.IsNullOrWhiteSpace(trimmed) ? "tutorhub" : trimmed;
        }
    }
}
