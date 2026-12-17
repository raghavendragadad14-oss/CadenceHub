using System.Text;
using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Core.Templates;
using CadenceHub.Infrastructure.Imports;

namespace CadenceHub.Tests;

public class BusinessDaysTests
{
    [Theory]
    [InlineData("2026-12-14", 0, "2026-12-14")] // Monday + 0
    [InlineData("2026-12-14", 1, "2026-12-15")] // Monday + 1 = Tuesday
    [InlineData("2026-12-18", 1, "2026-12-21")] // Friday + 1 = Monday
    [InlineData("2026-12-19", 1, "2026-12-21")] // Saturday + 1 = Monday
    [InlineData("2026-12-14", 10, "2026-12-28")]
    public void Adds_weekdays_only(string start, int days, string expected) =>
        Assert.Equal(DateTime.Parse(expected), BusinessDays.Add(DateTime.Parse(start), days));
}

public class MergeFieldTests
{
    private static Dictionary<string, string> Values() =>
        MergeFields.BuildValues(new Lead { FirstName = "Priya", LastName = "Sharma", Company = "Nexa" }, "Nexa", "Ravi", "Ravi Kumar", "ravi@x.com");

    [Fact]
    public void Fills_known_fields_case_insensitively() =>
        Assert.Equal("Hi Priya, from Ravi Kumar at {Unknown} re Nexa",
            MergeFields.Render("Hi {firstname}, from {Sender.Name} at {Unknown} re {Company}", Values()));

    [Fact]
    public void Lists_unknown_fields() =>
        Assert.Equal(["Frstname"], MergeFields.FindUnknown("Hi {Frstname} {LastName}", Values()));

    [Fact]
    public void Empty_text_renders_empty() => Assert.Equal("", MergeFields.Render(null, Values()));
}

public class SpreadsheetReaderTests
{
    private static ImportTable ReadCsv(string csv) =>
        SpreadsheetReader.Read(new MemoryStream(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray()), "people.csv");

    [Fact]
    public void Reads_headers_and_rows_and_skips_blank_lines()
    {
        var table = ReadCsv("First Name,Last Name,Email\nPriya,Sharma,p@x.com\n,,\nRavi,\"Kumar, Jr\",r@x.com\n");

        Assert.Equal(["First Name", "Last Name", "Email"], table.Headers);
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal("Kumar, Jr", table.Rows[1][1]);
    }

    [Fact]
    public void Detects_semicolons_and_makes_duplicate_headers_unique()
    {
        var table = ReadCsv("Name;Name;Phone\nA;B;1\n");

        Assert.Equal(3, table.Headers.Distinct().Count());
        Assert.Equal("1", table.Rows[0][2]);
    }

    [Fact]
    public void Rejects_other_file_types() =>
        Assert.ThrowsAny<Exception>(() => SpreadsheetReader.Read(new MemoryStream([1, 2, 3]), "people.pdf"));
}

public class ImportValidatorTests
{
    private static readonly ImportTable Table = new(
        ["First", "Last", "Company", "Email", "LinkedIn"],
        [
            ["Priya", "Sharma", "Nexa", "priya@nexa.com", ""],
            ["Ravi", "", "Nexa", "ravi@nexa.com", ""],
            ["Asha", "Rao", "", "not-an-email", "https://example.com/asha"],
            ["Dup", "One", "Acme", "PRIYA@nexa.com", ""],
            ["Old", "Lead", "Acme", "old@acme.com", ""],
        ]);

    private static readonly Dictionary<string, string> Mapping = new()
    {
        ["First"] = "FirstName", ["Last"] = "LastName", ["Company"] = "Company", ["Email"] = "Email", ["LinkedIn"] = "LinkedInUrl",
    };

    [Fact]
    public void Finds_errors_duplicates_and_new_rows()
    {
        var existing = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase) { ["old@acme.com"] = Guid.NewGuid() };

        var a = ImportValidator.Analyze(Table, Mapping, ImportTarget.Lead, existing);

        Assert.Equal(5, a.Total);
        Assert.Equal(1, a.New);          // Priya
        Assert.Equal(1, a.Duplicates);   // Old Lead already exists
        Assert.Equal(3, a.Errors);       // no last name; bad email, no company, bad LinkedIn; same email twice in file
        Assert.Equal(3, a.Rows[1].RowNumber); // row numbers match the spreadsheet (header is row 1)
        Assert.True(a.Rows[2].Errors.Count >= 3);
    }

    [Fact]
    public void Company_is_only_required_for_leads()
    {
        var a = ImportValidator.Analyze(Table, Mapping, ImportTarget.Contact, new Dictionary<string, Guid>());
        Assert.DoesNotContain(a.Rows[2].Errors, e => e.Contains("ompany"));
    }

    [Fact]
    public void Mapping_must_include_required_fields_once()
    {
        Assert.Throws<BusinessRuleException>(() => ImportValidator.ValidateMapping(new Dictionary<string, string> { ["First"] = "FirstName" }, ImportTarget.Lead));
        Assert.Throws<BusinessRuleException>(() => ImportValidator.ValidateMapping(
            new Dictionary<string, string> { ["A"] = "LastName", ["B"] = "LastName", ["C"] = "Company" }, ImportTarget.Lead));
        ImportValidator.ValidateMapping(new Dictionary<string, string> { ["A"] = "LastName", ["C"] = "Company" }, ImportTarget.Lead);
    }

    [Fact]
    public void Suggests_mapping_from_common_header_names()
    {
        var m = ImportFields.SuggestMapping(["First Name", "Surname", "E-mail", "Organisation", "Mystery"]);
        Assert.Equal("FirstName", m["First Name"]);
        Assert.Equal("Email", m["E-mail"]);
        Assert.Equal(ImportFields.Ignore, m["Mystery"]);
    }
}
