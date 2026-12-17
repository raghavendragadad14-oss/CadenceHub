using CadenceHub.Core.Common;

namespace CadenceHub.Core.Entities;

/// <summary>A planned sequence of steps that prospects move through.</summary>
public class Cadence : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public CadenceStatus Status { get; set; } = CadenceStatus.Draft;
    public Guid OwnerId { get; set; }

    public List<CadenceStep> Steps { get; set; } = [];
    public List<CadenceEnrollment> Enrollments { get; set; } = [];
}

public class CadenceStep : BaseEntity
{
    public Guid CadenceId { get; set; }
    public Cadence? Cadence { get; set; }

    /// <summary>1-based position in the cadence.</summary>
    public int Order { get; set; }

    public StepType Type { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Days after the previous step finishes before this step is due (0 = right away).
    /// For a Wait step this is how long the wait lasts.
    /// </summary>
    public int DelayDays { get; set; }

    public StepPriority Priority { get; set; } = StepPriority.Normal;

    /// <summary>Email template, call script or LinkedIn note used by the step.</summary>
    public Guid? TemplateId { get; set; }
    public Template? Template { get; set; }

    public LinkedInAction? LinkedInAction { get; set; }

    /// <summary>Instructions for a custom task step.</summary>
    public string? Instructions { get; set; }

    /// <summary>Email steps only: send automatically when due, from the rep's connected mailbox.</summary>
    public bool AutoSend { get; set; }

    /// <summary>Where to go after this step for particular outcomes. Others go to the next step.</summary>
    public List<StepBranch> Branches { get; set; } = [];

    /// <summary>The outcomes a step of this type can branch on.</summary>
    public static IReadOnlyList<StepOutcome> BranchOutcomes(StepType type) => type switch
    {
        StepType.Call => [StepOutcome.Connected, StepOutcome.LeftVoicemail, StepOutcome.NoAnswer, StepOutcome.WrongNumber],
        StepType.LinkedIn => [StepOutcome.Done, StepOutcome.AlreadyConnected, StepOutcome.NotOnLinkedIn],
        _ => [],
    };
}

public enum BranchAction
{
    /// <summary>Jump forward to a later step.</summary>
    GoToStep = 0,

    /// <summary>Finish the cadence for this prospect.</summary>
    EndCadence = 1,
}

/// <summary>"If the call was Connected, end the cadence" / "If No answer, go to step 5".</summary>
public class StepBranch : BaseEntity
{
    public Guid CadenceStepId { get; set; }
    public StepOutcome Outcome { get; set; }
    public BranchAction Action { get; set; }

    /// <summary>For GoToStep: a later step in the same cadence.</summary>
    public Guid? TargetStepId { get; set; }
}

/// <summary>One prospect (lead or contact) going through one cadence.</summary>
public class CadenceEnrollment : BaseEntity
{
    public Guid CadenceId { get; set; }
    public Cadence? Cadence { get; set; }

    public Guid? LeadId { get; set; }
    public Lead? Lead { get; set; }

    public Guid? ContactId { get; set; }
    public Contact? Contact { get; set; }

    /// <summary>The rep who works this prospect's steps.</summary>
    public Guid AssignedToId { get; set; }

    public EnrollmentStatus Status { get; set; } = EnrollmentStatus.Active;
    public int CurrentStepOrder { get; set; }
    public DateTime EnrolledAtUtc { get; set; }
    public DateTime? EndedAtUtc { get; set; }
    public string? EndReason { get; set; }

    public List<StepTask> Tasks { get; set; } = [];

    public ProspectBase? Prospect => (ProspectBase?)Lead ?? Contact;
}

/// <summary>
/// A step that is due for one enrollment: what shows in the Work Queue.
/// Wait steps also get a task, which the background job completes when it is due.
/// </summary>
public class StepTask : BaseEntity
{
    public Guid EnrollmentId { get; set; }
    public CadenceEnrollment? Enrollment { get; set; }

    public Guid CadenceStepId { get; set; }
    public CadenceStep? Step { get; set; }

    public int StepOrder { get; set; }
    public StepType Type { get; set; }
    public Guid AssignedToId { get; set; }
    public DateTime DueAtUtc { get; set; }
    public StepTaskStatus Status { get; set; } = StepTaskStatus.Open;
    public DateTime? CompletedAtUtc { get; set; }
    public StepOutcome Outcome { get; set; }
    public string? Notes { get; set; }
}
