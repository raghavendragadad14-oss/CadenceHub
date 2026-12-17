using System.ComponentModel.DataAnnotations;
using CadenceHub.Core.Entities;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace CadenceHub.Web.Models;

public record CadenceRow(Guid Id, string Name, CadenceStatus Status, int Steps, int Active, int Completed, string OwnerName, DateTime UpdatedLocal);

public class CadenceForm
{
    public Guid? Id { get; set; }

    [Required(ErrorMessage = "Enter a name"), StringLength(200)]
    public string Name { get; set; } = "";

    [StringLength(2000)]
    public string? Description { get; set; }
}

public class StepForm
{
    public Guid? Id { get; set; }
    public StepType Type { get; set; }

    [StringLength(200)]
    public string? Name { get; set; }

    [Range(0, 90, ErrorMessage = "Use 0 to 90 business days")]
    public int DelayDays { get; set; }

    public StepPriority Priority { get; set; }
    public Guid? TemplateId { get; set; }
    public LinkedInAction? LinkedInAction { get; set; }

    [StringLength(4000)]
    public string? Instructions { get; set; }

    public bool AutoSend { get; set; }

    /// <summary>Outcome name → "next", "end" or the id of a later step.</summary>
    public Dictionary<string, string>? Branches { get; set; }
}

public record BranchView(StepOutcome Outcome, BranchAction Action, int? TargetOrder, string? TargetName);

public record StepView(
    Guid Id, int Order, StepType Type, string Name, int DelayDays, StepPriority Priority,
    Guid? TemplateId, string? TemplateName, LinkedInAction? LinkedInAction, string? Instructions,
    int OpenTasks, bool AutoSend = false)
{
    public IReadOnlyList<BranchView> Branches { get; init; } = [];
    public Dictionary<StepOutcome, Guid?> BranchTargets { get; init; } = [];
}

public record MemberRow(
    Guid EnrollmentId, Guid ProspectId, bool IsLead, string Name, string? Company,
    EnrollmentStatus Status, int CurrentStep, string AssignedTo, DateTime EnrolledLocal, string? NextDue);

public class CadenceDetailsViewModel
{
    public Cadence Cadence { get; init; } = null!;
    public string OwnerName { get; init; } = "";
    public List<StepView> Steps { get; init; } = [];
    public string Tab { get; init; } = "steps";
    public bool CanEdit { get; init; }

    /// <summary>Active or paused members: while there are any, steps can't be removed or reordered.</summary>
    public int LiveMembers { get; init; }

    public int CompletedMembers { get; init; }
    public List<MemberRow> Members { get; init; } = [];
    public string MemberFilter { get; init; } = "live";
    public Dictionary<TemplateKind, List<SelectListItem>> Templates { get; init; } = [];
    public Guid? EditStepId { get; init; }
}

public class EnrollInput
{
    public Guid CadenceId { get; set; }
    public List<Guid> LeadIds { get; set; } = [];
    public List<Guid> ContactIds { get; set; } = [];
    public Guid? AssignedToId { get; set; }
    public string? ReturnUrl { get; set; }
}
