namespace TutorHub.Infrastructure.Redis;

// Redis stores password reset codes, reset tokens and request limits.
public sealed class RedisOptions
{
    public const string SectionName = "Redis";

    public string ConnectionString { get; set; } = string.Empty;

    public string InstanceName { get; set; } = "tutorhub:";

    public string NormalizedInstancePrefix => string.IsNullOrWhiteSpace(InstanceName)
        ? string.Empty
        : (InstanceName.EndsWith(':') ? InstanceName : $"{InstanceName}:");
}
