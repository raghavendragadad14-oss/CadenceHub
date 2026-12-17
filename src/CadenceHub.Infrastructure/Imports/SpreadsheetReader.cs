using System.Globalization;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;
using CadenceHub.Core.Common;

namespace CadenceHub.Infrastructure.Imports;

/// <summary>Rows of an uploaded file. Headers are unique; each row has one value per header.</summary>
public record ImportTable(IReadOnlyList<string> Headers, IReadOnlyList<string[]> Rows);

/// <summary>Reads CSV and Excel (.xlsx) files into headers and rows of text.</summary>
public static class SpreadsheetReader
{
    public const int MaxRows = 50_000;
    public static readonly string[] SupportedExtensions = [".csv", ".xlsx"];

    public static ImportTable Read(Stream stream, string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var table = ext switch
        {
            ".csv" => ReadCsv(stream),
            ".xlsx" => ReadXlsx(stream),
            _ => throw new BusinessRuleException("Upload a .csv or .xlsx file."),
        };

        if (table.Headers.Count == 0)
        {
            throw new BusinessRuleException("The file has no header row. The first row must hold the column names.");
        }

        if (table.Rows.Count > MaxRows)
        {
            throw new BusinessRuleException($"The file has {table.Rows.Count:N0} rows. The limit is {MaxRows:N0} per import; split it into smaller files.");
        }

        return table;
    }

    private static ImportTable ReadCsv(Stream stream)
    {
        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            DetectDelimiter = true,
            BadDataFound = null,
            MissingFieldFound = null,
            TrimOptions = TrimOptions.Trim,
        };

        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
        using var csv = new CsvReader(reader, config);

        if (!csv.Read())
        {
            return new ImportTable([], []);
        }

        csv.ReadHeader();
        var headers = MakeUnique(csv.HeaderRecord ?? []);
        var rows = new List<string[]>();
        while (csv.Read())
        {
            var row = new string[headers.Count];
            for (var i = 0; i < headers.Count; i++)
            {
                row[i] = csv.TryGetField<string>(i, out var value) ? value?.Trim() ?? "" : "";
            }

            if (row.Any(v => v.Length > 0))
            {
                rows.Add(row);
            }

            if (rows.Count > MaxRows)
            {
                break;
            }
        }

        return new ImportTable(headers, rows);
    }

    private static ImportTable ReadXlsx(Stream stream)
    {
        using var workbook = new XLWorkbook(stream);
        var sheet = workbook.Worksheets.FirstOrDefault();
        var used = sheet?.RangeUsed();
        if (used is null)
        {
            return new ImportTable([], []);
        }

        var firstRow = used.FirstRow();
        var lastColumn = used.LastColumn().ColumnNumber();
        var firstColumn = used.FirstColumn().ColumnNumber();
        var headers = MakeUnique(Enumerable.Range(firstColumn, lastColumn - firstColumn + 1)
            .Select(c => sheet!.Cell(firstRow.RowNumber(), c).GetFormattedString().Trim())
            .ToArray());

        var rows = new List<string[]>();
        foreach (var xlRow in used.RowsUsed().Skip(1))
        {
            var row = new string[headers.Count];
            for (var i = 0; i < headers.Count; i++)
            {
                row[i] = sheet!.Cell(xlRow.RowNumber(), firstColumn + i).GetFormattedString().Trim();
            }

            if (row.Any(v => v.Length > 0))
            {
                rows.Add(row);
            }

            if (rows.Count > MaxRows)
            {
                break;
            }
        }

        return new ImportTable(headers, rows);
    }

    /// <summary>Gives blank or repeated headers a unique name, e.g. "Column 3" or "Email (2)".</summary>
    private static List<string> MakeUnique(string[] raw)
    {
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            var name = string.IsNullOrWhiteSpace(raw[i]) ? $"Column {i + 1}" : raw[i].Trim();
            if (seen.TryGetValue(name, out var count))
            {
                seen[name] = count + 1;
                name = $"{name} ({count + 1})";
            }
            else
            {
                seen[name] = 1;
            }

            result.Add(name);
        }

        return result;
    }
}
