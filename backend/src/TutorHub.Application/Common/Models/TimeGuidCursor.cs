using System.Text;

namespace TutorHub.Application.Common.Models;

/// <summary>Wire format shared by the inbox, messages and notifications. Only the inbox accepts null time.</summary>
internal static class TimeGuidCursor
{
    public static string Encode(DateTime? time, Guid id)
    {
        var raw = $"{time?.Ticks.ToString() ?? "null"}_{id}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
    }

    public static bool TryDecode(string? token, out DateTime? time, out Guid id)
    {
        time = null;
        id = Guid.Empty;
        if (string.IsNullOrWhiteSpace(token)) return false;

        string raw;
        try
        {
            raw = Encoding.UTF8.GetString(Convert.FromBase64String(token));
        }
        catch (FormatException)
        {
            return false;
        }

        var parts = raw.Split('_', 2);
        if (parts.Length != 2 || !Guid.TryParse(parts[1], out id)) return false;
        if (parts[0] == "null") return true;
        if (!long.TryParse(parts[0], out var ticks) || ticks < 0 || ticks > DateTime.MaxValue.Ticks) return false;

        time = new DateTime(ticks, DateTimeKind.Utc);
        return true;
    }
}
