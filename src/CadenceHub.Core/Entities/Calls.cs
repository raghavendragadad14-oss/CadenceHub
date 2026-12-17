using CadenceHub.Core.Common;

namespace CadenceHub.Core.Entities;

public enum TelephonyProviderKind
{
    Test = 0,
    Twilio = 1,
}

/// <summary>
/// Where a click-to-call is. Calls are "bridged": the provider rings the rep's phone first,
/// then dials the prospect once the rep answers.
/// </summary>
public enum CallStatus
{
    /// <summary>Ringing the rep's own phone.</summary>
    CallingRep = 0,
    /// <summary>Rep answered; the prospect's phone is ringing.</summary>
    Ringing = 1,
    InProgress = 2,
    Completed = 3,
    NoAnswer = 4,
    Busy = 5,
    Failed = 6,
    /// <summary>The rep didn't pick up their own phone, or hung up before the prospect answered.</summary>
    RepMissed = 7,
}

public static class CallStatusExtensions
{
    public static bool IsFinal(this CallStatus s) => s >= CallStatus.Completed;
}

/// <summary>A phone call placed through the telephony provider.</summary>
public class PhoneCall : BaseEntity
{
    public Guid UserId { get; set; }
    public Guid? LeadId { get; set; }
    public Guid? ContactId { get; set; }

    /// <summary>The cadence call step this was made for, if any.</summary>
    public Guid? StepTaskId { get; set; }

    /// <summary>The timeline entry written when the call was logged.</summary>
    public Guid? ActivityId { get; set; }

    public TelephonyProviderKind Provider { get; set; }
    public string? ProviderCallId { get; set; }

    /// <summary>The rep's phone that was rung first.</summary>
    public string AgentNumber { get; set; } = string.Empty;
    public string ToNumber { get; set; } = string.Empty;

    public CallStatus Status { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public DateTime? AnsweredAtUtc { get; set; }
    public DateTime? EndedAtUtc { get; set; }

    /// <summary>Talk time with the prospect, in seconds.</summary>
    public int DurationSeconds { get; set; }

    public bool Recorded { get; set; }
    public bool HasRecording { get; set; }

    public StepOutcome Outcome { get; set; }
    public string? Notes { get; set; }
    public DateTime? LoggedAtUtc { get; set; }
    public string? Error { get; set; }
}
