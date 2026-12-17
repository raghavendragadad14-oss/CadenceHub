using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Imports;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace CadenceHub.Web.Models;

public class ImportMapViewModel
{
    public ImportJob Job { get; init; } = null!;
    public IReadOnlyList<string> Headers { get; init; } = [];
    public IReadOnlyList<string[]> SampleRows { get; init; } = [];
    public Dictionary<string, string> Mapping { get; init; } = [];
    public List<SelectListItem> Owners { get; init; } = [];
    public List<SelectListItem> Cadences { get; init; } = [];
    public bool HasAssignmentRules { get; init; }
}

public class ImportMapForm
{
    public ImportTarget Target { get; set; }

    /// <summary>Field key chosen for each column, in the same order as the file's headers.</summary>
    public List<string> Fields { get; set; } = [];

    public DuplicateHandling DuplicateHandling { get; set; }
    public Guid OwnerId { get; set; }
    public string? LeadSource { get; set; }
    public Guid? CadenceId { get; set; }
    public bool UseAssignmentRules { get; set; }
}

public class ImportPreviewViewModel
{
    public ImportJob Job { get; init; } = null!;
    public ImportAnalysis Analysis { get; init; } = null!;
    public string OwnerName { get; init; } = "";
    public string? CadenceName { get; init; }
    public List<(string Column, string Field)> Matches { get; init; } = [];
}

public class ImportStatusViewModel
{
    public ImportJob Job { get; init; } = null!;
    public string? CadenceName { get; init; }
}
