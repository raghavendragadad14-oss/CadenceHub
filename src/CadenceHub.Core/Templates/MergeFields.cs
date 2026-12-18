using System.Text.RegularExpressions;
using CadenceHub.Core.Entities;

namespace CadenceHub.Core.Templates;

/// <summary>
/// Fills merge fields like {FirstName} or {Sender.Name} in templates.
/// Unknown fields are left as they are so the rep can see and fix them.
/// </summary>
public static partial class MergeFields
{
    public static readonly IReadOnlyList<(string Key, string Description)> Available =
    [
        ("FirstName", "Prospect's first name"),
        ("LastName", "Prospect's last name"),
        ("FullName", "Prospect's full name"),
        ("Company", "Company or account name"),
        ("Title", "Job title"),
        ("City", "City"),
        ("Email", "Prospect's email"),
        ("Sender.FirstName", "Your first name"),
        ("Sender.Name", "Your full name"),
        ("Sender.Email", "Your email"),
        ("Sender.BookingLink", "Your booking page link, where they pick a meeting time"),
    ];

    public static Dictionary<string, string> BuildValues(
        ProspectBase prospect, string? company, string senderFirstName, string senderFullName, string? senderEmail,
        string? senderBookingLink = null)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["FirstName"] = prospect.FirstName ?? "",
            ["LastName"] = prospect.LastName,
            ["FullName"] = prospect.FullName,
            ["Company"] = company ?? "",
            ["Title"] = prospect.Title ?? "",
            ["City"] = prospect.City ?? "",
            ["Email"] = prospect.Email ?? "",
            ["Sender.FirstName"] = senderFirstName,
            ["Sender.Name"] = senderFullName,
            ["Sender.Email"] = senderEmail ?? "",
        };

        // Without a booking page the field stays unknown, so the rep is warned instead of sending an empty link.
        if (!string.IsNullOrEmpty(senderBookingLink)) values["Sender.BookingLink"] = senderBookingLink;
        return values;
    }

    public static string Render(string? text, IReadOnlyDictionary<string, string> values)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return FieldPattern().Replace(text, m =>
            values.TryGetValue(m.Groups[1].Value, out var value) ? value : m.Value);
    }

    /// <summary>Merge fields in the text that have no known value, e.g. a typo like {Frstname}.</summary>
    public static IReadOnlyList<string> FindUnknown(string? text, IReadOnlyDictionary<string, string> values) =>
        string.IsNullOrEmpty(text)
            ? []
            : FieldPattern().Matches(text)
                .Select(m => m.Groups[1].Value)
                .Where(k => !values.ContainsKey(k))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

    [GeneratedRegex(@"\{([A-Za-z]+(?:\.[A-Za-z]+)?)\}")]
    private static partial Regex FieldPattern();
}
