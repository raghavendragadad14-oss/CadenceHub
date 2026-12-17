using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Reports;
using CadenceHub.Web.Controllers;

namespace CadenceHub.Web.Models;

public class ReportOverviewViewModel
{
    public ReportPageInfo Page { get; init; } = new();
    public OverviewReport Report { get; init; } = null!;
    public Dictionary<Guid, string> RepNames { get; init; } = [];
}

public class ReportCadencesViewModel
{
    public ReportPageInfo Page { get; init; } = new();
    public List<CadenceReport> Rows { get; init; } = [];
}

public class ReportCadenceViewModel
{
    public ReportPageInfo Page { get; init; } = new();
    public Cadence Cadence { get; init; } = null!;
    public CadenceReport? Summary { get; init; }
    public List<StepReport> Steps { get; init; } = [];
}
