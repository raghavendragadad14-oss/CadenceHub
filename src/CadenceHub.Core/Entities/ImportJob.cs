using CadenceHub.Core.Common;

namespace CadenceHub.Core.Entities;

/// <summary>One prospect import from a CSV or Excel file, with its settings and results.</summary>
public class ImportJob : BaseEntity
{
    public string FileName { get; set; } = string.Empty;

    /// <summary>Where the uploaded file is stored on the server (relative to the import folder).</summary>
    public string StoredFileName { get; set; } = string.Empty;

    public ImportTarget Target { get; set; }
    public ImportStatus Status { get; set; } = ImportStatus.Uploaded;

    /// <summary>JSON: file column name → field key (e.g. "First Name" → "FirstName").</summary>
    public string? MappingJson { get; set; }

    public DuplicateHandling DuplicateHandling { get; set; }
    public Guid OwnerId { get; set; }
    public string? LeadSource { get; set; }
    public Guid? CadenceId { get; set; }

    /// <summary>Leads only: let assignment rules pick owners (and cadences) for new leads.</summary>
    public bool UseAssignmentRules { get; set; }
    public int AssignedByRulesCount { get; set; }

    public int TotalRows { get; set; }
    public int CreatedCount { get; set; }
    public int UpdatedCount { get; set; }
    public int SkippedCount { get; set; }
    public int ErrorCount { get; set; }
    public int EnrolledCount { get; set; }

    /// <summary>CSV of failed rows with a reason column, for download.</summary>
    public string? ErrorFileName { get; set; }
    public string? FailureMessage { get; set; }

    public DateTime? StartedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
}
