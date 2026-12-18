namespace CadenceHub.Web.Infrastructure;

/// <summary>The time zones offered when picking a user's zone (IANA ids, which .NET resolves on Windows and Linux).</summary>
public static class TimeZones
{
    public static readonly IReadOnlyList<(string Id, string Name)> All =
    [
        ("Asia/Kolkata", "India (IST)"),
        ("Asia/Dubai", "Dubai (GST)"),
        ("Asia/Singapore", "Singapore"),
        ("Asia/Tokyo", "Tokyo"),
        ("Australia/Sydney", "Sydney"),
        ("Europe/London", "London"),
        ("Europe/Berlin", "Berlin, Paris"),
        ("America/New_York", "New York (Eastern)"),
        ("America/Chicago", "Chicago (Central)"),
        ("America/Denver", "Denver (Mountain)"),
        ("America/Los_Angeles", "Los Angeles (Pacific)"),
        ("UTC", "UTC"),
    ];

    public static bool IsKnown(string? id) => All.Any(z => z.Id == id);

    /// <summary>
    /// Maps another name for a listed zone to the listed one, e.g. the browser's old "Asia/Calcutta"
    /// to "Asia/Kolkata". Unlisted zones come back unchanged.
    /// </summary>
    public static string Canonical(string id)
    {
        if (IsKnown(id) || !TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out var windowsId)) return id;
        return All.FirstOrDefault(z => TimeZoneInfo.TryConvertIanaIdToWindowsId(z.Id, out var w) && w == windowsId).Id ?? id;
    }

    public static string Name(string id) => All.FirstOrDefault(z => z.Id == id).Name ?? id;
}
