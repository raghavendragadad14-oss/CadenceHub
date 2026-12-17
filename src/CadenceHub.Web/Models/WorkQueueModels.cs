using CadenceHub.Core.Entities;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace CadenceHub.Web.Models;

public record QueueRow(
    Guid TaskId, StepType Type, int StepOrder, string StepName, StepPriority Priority,
    Guid ProspectId, bool IsLead, string ProspectName, string? Title, string? Company,
    Guid CadenceId, string CadenceName, DateTime DueLocal, string DueText, bool IsOverdue);

public class WorkQueueViewModel
{
    public string When { get; init; } = "today";
    public StepType? Type { get; init; }
    public Guid? CadenceId { get; init; }
    public List<QueueRow> Rows { get; init; } = [];
    public int OverdueCount { get; init; }
    public int TodayCount { get; init; }
    public int UpcomingCount { get; init; }
    public Dictionary<StepType, int> TypeCounts { get; init; } = [];
    public List<SelectListItem> Cadences { get; init; } = [];
}

public class WorkStepViewModel
{
    public StepTask Task { get; init; } = null!;
    public CadenceStep Step { get; init; } = null!;
    public ProspectBase Prospect { get; init; } = null!;
    public bool IsLead { get; init; }
    public string? Company { get; init; }
    public Guid? AccountId { get; init; }
    public string CadenceName { get; init; } = "";
    public int StepCount { get; init; }
    public string DueText { get; init; } = "";
    public bool IsOverdue { get; init; }
    public string? Subject { get; init; }
    public string? Body { get; init; }
    public IReadOnlyList<string> UnknownFields { get; init; } = [];
    public int QueuePosition { get; init; }
    public int QueueTotal { get; init; }
    public Guid? NextTaskId { get; init; }
    public bool CanWork { get; init; }
    public string? BlockedReason { get; init; }
    public ActivityPanelViewModel Activity { get; init; } = null!;

    /// <summary>The rep's mailbox, or null when none is connected.</summary>
    public MailboxConnection? Mailbox { get; init; }

    public bool AutoSend { get; init; }

    /// <summary>Click-to-call for call steps; null for other steps or Do not call prospects.</summary>
    public CadenceHub.Web.Controllers.CallBarModel? CallBar { get; init; }
}
