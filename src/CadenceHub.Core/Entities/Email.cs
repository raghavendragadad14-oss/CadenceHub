using CadenceHub.Core.Common;

namespace CadenceHub.Core.Entities;

/// <summary>Where a rep's email is sent from.</summary>
public enum MailProviderKind
{
    /// <summary>Outlook / Microsoft 365 through Microsoft Graph.</summary>
    Microsoft365 = 0,

    /// <summary>A pretend mailbox for demos and testing. Nothing leaves the app.</summary>
    TestMailbox = 1,
}

public enum MailboxStatus
{
    Connected = 0,

    /// <summary>The sign-in expired or was revoked; the rep must connect again.</summary>
    NeedsReconnect = 1,

    /// <summary>The rep disconnected it. Kept so past emails still point at it.</summary>
    Disconnected = 2,
}

public enum EmailDirection
{
    Outbound = 0,
    Inbound = 1,
}

public enum EmailStatus
{
    Sending = 0,
    Sent = 1,
    Failed = 2,
    Replied = 3,
    Bounced = 4,
    Received = 5,
}

/// <summary>A rep's mailbox. One row per user; reconnecting reuses it.</summary>
public class MailboxConnection : BaseEntity
{
    public Guid UserId { get; set; }
    public MailProviderKind Provider { get; set; }
    public string EmailAddress { get; set; } = string.Empty;
    public string? DisplayName { get; set; }

    /// <summary>OAuth refresh token, encrypted with ASP.NET Core Data Protection. Never shown or logged.</summary>
    public string? ProtectedRefreshToken { get; set; }

    public MailboxStatus Status { get; set; } = MailboxStatus.Connected;
    public string? LastError { get; set; }
    public DateTime ConnectedAtUtc { get; set; }

    /// <summary>Replies received before this time have already been checked.</summary>
    public DateTime? LastSyncedAtUtc { get; set; }
}

/// <summary>An email sent to, or received from, a prospect through a connected mailbox.</summary>
public class EmailMessage : BaseEntity
{
    public EmailDirection Direction { get; set; }
    public EmailStatus Status { get; set; }
    public Guid MailboxId { get; set; }
    public Guid UserId { get; set; }

    public Guid? LeadId { get; set; }
    public Guid? ContactId { get; set; }
    public Guid? EnrollmentId { get; set; }
    public Guid? StepTaskId { get; set; }

    /// <summary>For an inbound reply, the outbound email it answers.</summary>
    public Guid? InReplyToId { get; set; }

    public string FromAddress { get; set; } = string.Empty;
    public string ToAddress { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;

    /// <summary>Plain text as the rep wrote it (outbound) or a preview of the reply (inbound).</summary>
    public string? Body { get; set; }

    public string? ProviderMessageId { get; set; }
    public string? ConversationId { get; set; }
    public string? InternetMessageId { get; set; }

    public DateTime? SentAtUtc { get; set; }
    public DateTime? RepliedAtUtc { get; set; }

    /// <summary>True when the email was sent by the auto-send job rather than a rep.</summary>
    public bool SentAutomatically { get; set; }

    public string? Error { get; set; }
}
