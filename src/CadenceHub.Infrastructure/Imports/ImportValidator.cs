using System.Net.Mail;
using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;

namespace CadenceHub.Infrastructure.Imports;

public class ImportRowResult
{
    /// <summary>Row number as the user sees it in the file (header is row 1).</summary>
    public int RowNumber { get; init; }
    public string[] Raw { get; init; } = [];
    public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);
    public List<string> Errors { get; } = [];

    /// <summary>Id of an existing lead or contact with the same email.</summary>
    public Guid? ExistingId { get; set; }

    public bool IsValid => Errors.Count == 0;

    public string? Get(string key) => Values.TryGetValue(key, out var v) && v.Length > 0 ? v : null;
}

public record ImportAnalysis(IReadOnlyList<ImportRowResult> Rows)
{
    public int Total => Rows.Count;
    public int Errors => Rows.Count(r => !r.IsValid);
    public int Duplicates => Rows.Count(r => r.IsValid && r.ExistingId.HasValue);
    public int New => Rows.Count(r => r.IsValid && !r.ExistingId.HasValue);
}

/// <summary>Checks mapped rows: required fields, email format, lengths and duplicates.</summary>
public static class ImportValidator
{
    /// <summary>Throws if the mapping misses a required field or uses a field twice.</summary>
    public static void ValidateMapping(IReadOnlyDictionary<string, string> mapping, ImportTarget target)
    {
        var mapped = mapping.Values.Where(v => v != ImportFields.Ignore).ToList();
        var twice = mapped.GroupBy(v => v).Where(g => g.Count() > 1).Select(g => ImportFields.Find(g.Key)?.Label ?? g.Key).ToList();
        if (twice.Count > 0)
        {
            throw new BusinessRuleException($"Each field can be matched to one column only: {string.Join(", ", twice)}.");
        }

        var missing = ImportFields.All
            .Where(f => ImportFields.IsRequired(f, target) && !mapped.Contains(f.Key))
            .Select(f => f.Label)
            .ToList();
        if (missing.Count > 0)
        {
            throw new BusinessRuleException($"Match a column to: {string.Join(", ", missing)}.");
        }
    }

    /// <param name="existingByEmail">Existing records of the target type, keyed by lower-case email.</param>
    public static ImportAnalysis Analyze(
        ImportTable table,
        IReadOnlyDictionary<string, string> mapping,
        ImportTarget target,
        IReadOnlyDictionary<string, Guid> existingByEmail)
    {
        var columnFor = new Dictionary<string, int>();
        for (var i = 0; i < table.Headers.Count; i++)
        {
            if (mapping.TryGetValue(table.Headers[i], out var key) && key != ImportFields.Ignore)
            {
                columnFor[key] = i;
            }
        }

        var seenEmails = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var results = new List<ImportRowResult>(table.Rows.Count);

        for (var r = 0; r < table.Rows.Count; r++)
        {
            var raw = table.Rows[r];
            var row = new ImportRowResult { RowNumber = r + 2, Raw = raw };

            foreach (var (key, col) in columnFor)
            {
                var value = col < raw.Length ? raw[col].Trim() : "";
                var field = ImportFields.Find(key)!;
                if (value.Length > field.MaxLength)
                {
                    row.Errors.Add($"{field.Label} is longer than {field.MaxLength} characters");
                }

                row.Values[key] = value;
            }

            foreach (var field in ImportFields.All.Where(f => ImportFields.IsRequired(f, target)))
            {
                if (row.Get(field.Key) is null)
                {
                    row.Errors.Add($"{field.Label} is empty");
                }
            }

            var email = row.Get("Email");
            if (email is not null)
            {
                if (!IsValidEmail(email))
                {
                    row.Errors.Add($"\"{email}\" isn't a valid email");
                }
                else if (seenEmails.TryGetValue(email, out var firstRow))
                {
                    row.Errors.Add($"Same email as row {firstRow} in this file");
                }
                else
                {
                    seenEmails[email] = row.RowNumber;
                    if (existingByEmail.TryGetValue(email.ToLowerInvariant(), out var existingId))
                    {
                        row.ExistingId = existingId;
                    }
                }
            }

            var linkedIn = row.Get("LinkedInUrl");
            if (linkedIn is not null && !linkedIn.Contains("linkedin.com", StringComparison.OrdinalIgnoreCase))
            {
                row.Errors.Add("LinkedIn URL must be a linkedin.com address");
            }

            results.Add(row);
        }

        return new ImportAnalysis(results);
    }

    public static bool IsValidEmail(string email) =>
        MailAddress.TryCreate(email, out var address)
        && address.Address == email
        && address.Host.Contains('.');
}
