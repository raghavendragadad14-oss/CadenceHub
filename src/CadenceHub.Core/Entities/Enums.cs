namespace CadenceHub.Core.Entities;

public enum LeadStatus
{
    New = 0,
    Working = 1,
    Nurturing = 2,
    Qualified = 3,
    Unqualified = 4,
    Converted = 5,
}

/// <summary>Kinds of reusable content: email templates, call scripts and LinkedIn notes.</summary>
public enum TemplateKind
{
    Email = 0,
    CallScript = 1,
    LinkedInNote = 2,
}

public enum CadenceStatus
{
    Draft = 0,
    Active = 1,
    Paused = 2,
    Archived = 3,
}

public enum StepType
{
    Email = 0,
    Call = 1,
    LinkedIn = 2,
    Task = 3,
    Wait = 4,
}

public enum LinkedInAction
{
    ViewProfile = 0,
    ConnectionRequest = 1,
    Message = 2,
    EngageWithPost = 3,
}

public enum StepPriority
{
    Normal = 0,
    High = 1,
}

public enum EnrollmentStatus
{
    Active = 0,
    Paused = 1,
    Completed = 2,
    Removed = 3,
}

public enum StepTaskStatus
{
    Open = 0,
    Completed = 1,
    Skipped = 2,
    Cancelled = 3,
}

/// <summary>What happened on a call, email or LinkedIn step. Later phases branch on it.</summary>
public enum StepOutcome
{
    None = 0,
    // Call
    Connected = 10,
    LeftVoicemail = 11,
    NoAnswer = 12,
    WrongNumber = 13,
    // Email
    Sent = 20,
    // LinkedIn
    Done = 30,
    AlreadyConnected = 31,
    NotOnLinkedIn = 32,
}

public enum ActivityType
{
    Email = 0,
    Call = 1,
    LinkedIn = 2,
    Task = 3,
    Event = 4,
    Note = 5,
    Cadence = 6,
}

public enum ActivityStatus
{
    Open = 0,
    Completed = 1,
}

public enum ImportTarget
{
    Lead = 0,
    Contact = 1,
}

public enum DuplicateHandling
{
    Skip = 0,
    Update = 1,
    CreateAnyway = 2,
}

public enum ImportStatus
{
    Uploaded = 0,
    Queued = 1,
    Running = 2,
    Completed = 3,
    Failed = 4,
}
