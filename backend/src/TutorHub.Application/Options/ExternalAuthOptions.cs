namespace TutorHub.Application.Options;

/// <summary>
/// Google Identity Services configuration. Only the public OAuth Client ID is required
/// to verify Google ID tokens via <c>Google.Apis.Auth</c>; leaving it blank disables
/// Google Sign-In cleanly.
/// </summary>
public class GoogleAuthOptions
{
    public string ClientId { get; set; } = string.Empty;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId);
}

/// <summary>Root options for external sign-in, bound from the ExternalAuth section.</summary>
public class ExternalAuthOptions
{
    public const string SectionName = "ExternalAuth";

    public GoogleAuthOptions Google { get; set; } = new();
}
