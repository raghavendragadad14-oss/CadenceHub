using CadenceHub.Core.Entities;

namespace CadenceHub.Infrastructure.Imports;

public record ImportField(string Key, string Label, int MaxLength, bool RequiredForLead, bool RequiredForContact, string[] Aliases);

/// <summary>Fields a file column can be mapped to, with common header spellings for automatic matching.</summary>
public static class ImportFields
{
    public const string Ignore = "";

    public static readonly IReadOnlyList<ImportField> All =
    [
        new("FirstName", "First name", 100, false, false, ["first name", "firstname", "first", "given name", "fname"]),
        new("LastName", "Last name", 100, true, true, ["last name", "lastname", "last", "surname", "family name", "lname"]),
        new("Company", "Company", 200, true, false, ["company", "company name", "account", "account name", "organization", "organisation", "employer"]),
        new("Title", "Title", 150, false, false, ["title", "job title", "designation", "position", "role"]),
        new("Email", "Email", 256, false, false, ["email", "email address", "e-mail", "mail", "work email"]),
        new("Phone", "Phone", 40, false, false, ["phone", "phone number", "work phone", "telephone", "office phone"]),
        new("MobilePhone", "Mobile", 40, false, false, ["mobile", "mobile phone", "mobile number", "cell", "cell phone"]),
        new("LinkedInUrl", "LinkedIn URL", 300, false, false, ["linkedin", "linkedin url", "linkedin profile", "linkedin link"]),
        new("City", "City", 100, false, false, ["city", "town"]),
        new("Country", "Country", 100, false, false, ["country"]),
        new("LeadSource", "Lead source", 100, false, false, ["lead source", "source"]),
    ];

    public static ImportField? Find(string key) => All.FirstOrDefault(f => f.Key == key);

    public static bool IsRequired(ImportField field, ImportTarget target) =>
        target == ImportTarget.Lead ? field.RequiredForLead : field.RequiredForContact;

    /// <summary>Guesses a field for each file column from its header text.</summary>
    public static Dictionary<string, string> SuggestMapping(IEnumerable<string> headers)
    {
        var used = new HashSet<string>();
        var mapping = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var header in headers)
        {
            var normalized = Normalize(header);
            var match = All.FirstOrDefault(f => !used.Contains(f.Key)
                && (Normalize(f.Key) == normalized || f.Aliases.Any(a => Normalize(a) == normalized)));
            mapping[header] = match?.Key ?? Ignore;
            if (match is not null)
            {
                used.Add(match.Key);
            }
        }

        return mapping;
    }

    private static string Normalize(string s) =>
        new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
