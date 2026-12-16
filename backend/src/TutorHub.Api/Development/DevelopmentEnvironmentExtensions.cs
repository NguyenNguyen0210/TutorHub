
namespace TutorHub.Api.Development;

internal static class DevelopmentEnvironmentExtensions
{
    internal static void AddDevelopmentEnvironment(this WebApplicationBuilder builder)
    {
        // .env loader is Development-only and never overrides real environment
        // variables (container/CI secrets always win).
        if (builder.Environment.IsDevelopment())
        {
            var searchDir = new DirectoryInfo(Directory.GetCurrentDirectory());
            while (searchDir != null)
            {
                var dotenv = Path.Combine(searchDir.FullName, ".env");
                if (File.Exists(dotenv))
                {
                    foreach (var line in File.ReadAllLines(dotenv))
                    {
                        var trimmed = line.Trim();
                        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.StartsWith('#')) continue;
                        var parts = trimmed.Split('=', 2);
                        if (parts.Length == 2)
                        {
                            var key = parts[0].Trim();
                            if (Environment.GetEnvironmentVariable(key) == null)
                            {
                                var val = parts[1].Trim().Trim('"', '\'');
                                Environment.SetEnvironmentVariable(key, val);
                            }
                        }
                    }
                    break;
                }
                searchDir = searchDir.Parent;
            }
        }

        builder.Configuration.AddEnvironmentVariables();
    }
}
