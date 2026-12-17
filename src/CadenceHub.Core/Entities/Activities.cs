using CadenceHub.Core.Common;

namespace CadenceHub.Core.Entities;

/// <summary>
/// One item in a record's activity timeline: an email, call, LinkedIn touch, task,
/// meeting, note, or a cadence event (added, paused, completed).
/// Open tasks and future events show under "Upcoming and overdue".
/// </summary>
public class Activity : BaseEntity
{
    public ActivityType Type { get; set; }
    public ActivityStatus Status { get; set; } = ActivityStatus.Completed;
    public string Subject { get; set; } = string.Empty;
    public string? Body { get; set; }
    public StepOutcome Outcome { get; set; }

    /// <summary>When it happened (completed items) or when it is due (open items).</summary>
    public DateTime OccurredAtUtc { get; set; }
    public DateTime? DueAtUtc { get; set; }

    public Guid? LeadId { get; set; }
    public Guid? ContactId { get; set; }
    public Guid? AccountId { get; set; }

    public Guid? EnrollmentId { get; set; }
    public Guid? StepTaskId { get; set; }

    /// <summary>The phone call this entry logs, for its length and recording.</summary>
    public Guid? PhoneCallId { get; set; }

    public Guid OwnerId { get; set; }
}
