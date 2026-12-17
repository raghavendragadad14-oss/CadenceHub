using CadenceHub.Core.Entities;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace CadenceHub.Web.Models;

public record Paged<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total)
{
    public int Pages => Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));
    public bool HasPrevious => Page > 1;
    public bool HasNext => Page < Pages;
}

/// <summary>One line in the activity timeline or the "Upcoming and overdue" list.</summary>
public class TimelineItem
{
    public Guid Id { get; init; }
    public ActivityType Type { get; init; }
    public string Title { get; init; } = "";
    public string? Text { get; init; }
    public DateTime WhenLocal { get; init; }
    public string WhenText { get; init; } = "";
    public bool IsOverdue { get; init; }
    public string? OwnerName { get; init; }

    /// <summary>Open cadence step: link to work it in the Work Queue.</summary>
    public string? WorkUrl { get; init; }

    /// <summary>Open manual task or event that can be marked done here.</summary>
    public bool CanComplete { get; init; }

    /// <summary>For calls placed through CadenceHub: "3:12 · +91 98200 77889".</summary>
    public string? CallInfo { get; init; }
    public string? RecordingUrl { get; init; }
}

public class ActivityPanelViewModel
{
    public Guid? LeadId { get; init; }
    public Guid? ContactId { get; init; }
    public Guid? AccountId { get; init; }
    public string ReturnUrl { get; init; } = "/";
    public string? Filter { get; init; }
    public bool ShowQuickActions { get; init; } = true;
    public List<TimelineItem> Upcoming { get; init; } = [];
    public List<IGrouping<string, TimelineItem>> PastByMonth { get; init; } = [];
}

public class CadenceStepChip
{
    public int Order { get; init; }
    public StepType Type { get; init; }
    public string Name { get; init; } = "";
}

/// <summary>The prospect's current cadence (if any) and the "Add to cadence" form.</summary>
public class CadencePanelViewModel
{
    public Guid? LeadId { get; init; }
    public Guid? ContactId { get; init; }
    public string ReturnUrl { get; init; } = "/";

    public Guid? EnrollmentId { get; init; }
    public Guid? CadenceId { get; init; }
    public string? CadenceName { get; init; }
    public EnrollmentStatus? Status { get; init; }
    public int CurrentStepOrder { get; init; }
    public List<CadenceStepChip> Steps { get; init; } = [];
    public Guid? OpenTaskId { get; init; }
    public string? OpenTaskDueText { get; init; }

    public List<SelectListItem> ActiveCadences { get; init; } = [];
    public bool CanEnroll { get; init; }
}

public record CadenceHistoryRow(Guid CadenceId, string CadenceName, DateTime StartedLocal, DateTime? EndedLocal, EnrollmentStatus Status, string? EndReason);
