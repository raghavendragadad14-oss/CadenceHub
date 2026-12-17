using CadenceHub.Core.Entities;

namespace CadenceHub.Infrastructure.Email;

/// <summary>Settings for signing in to Microsoft 365. Put ClientSecret in user secrets or the server's environment, never in appsettings.json.</summary>
public class MicrosoftOptions
{
    /// <summary>Directory (tenant) ID, or "organizations" to allow any work or school account.</summary>
    public string TenantId { get; set; } = "organizations";

    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);

    /// <summary>Delegated permissions the rep grants when connecting.</summary>
    public const string Scopes = "openid email offline_access User.Read Mail.ReadWrite Mail.Send Calendars.ReadWrite";
}

public class EmailOptions
{
    /// <summary>Lets reps connect a pretend mailbox for demos. Turn off in production.</summary>
    public bool AllowTestMailbox { get; set; } = true;

    /// <summary>Most emails the auto-send job sends in one run.</summary>
    public int AutoSendBatchSize { get; set; } = 100;
}

public record OutgoingMail(string ToAddress, string? ToName, string Subject, string BodyHtml);

public record SentMail(string? ProviderMessageId, string? ConversationId, string? InternetMessageId);

public record ReceivedMail(
    string ProviderMessageId,
    string? ConversationId,
    string? InternetMessageId,
    string FromAddress,
    string? FromName,
    string Subject,
    string? BodyPreview,
    DateTime ReceivedAtUtc)
{
    /// <summary>A "could not deliver" notice from the mail server rather than a real reply.</summary>
    public bool IsUndeliverable =>
        Subject.StartsWith("Undeliverable", StringComparison.OrdinalIgnoreCase)
        || Subject.StartsWith("Delivery Status Notification", StringComparison.OrdinalIgnoreCase)
        || FromAddress.StartsWith("postmaster@", StringComparison.OrdinalIgnoreCase)
        || FromAddress.StartsWith("mailer-daemon@", StringComparison.OrdinalIgnoreCase);
}

public record OutgoingEvent(string Subject, string? Body, DateTime StartUtc, DateTime EndUtc, string AttendeeAddress, string? AttendeeName);

/// <summary>A mailbox problem. <see cref="NeedsReconnect"/> means the rep has to sign in again.</summary>
public class MailProviderException(string message, bool needsReconnect = false, Exception? inner = null) : Exception(message, inner)
{
    public bool NeedsReconnect { get; } = needsReconnect;
}

/// <summary>Sends and reads mail for one kind of mailbox.</summary>
public interface IMailProvider
{
    MailProviderKind Kind { get; }

    Task<SentMail> SendAsync(MailboxConnection mailbox, OutgoingMail mail, CancellationToken ct = default);

    /// <summary>Inbox messages received at or after <paramref name="sinceUtc"/>, oldest first.</summary>
    Task<IReadOnlyList<ReceivedMail>> GetReceivedAsync(MailboxConnection mailbox, DateTime sinceUtc, CancellationToken ct = default);

    /// <summary>Creates a calendar event and sends the invite to the attendee.</summary>
    Task CreateEventAsync(MailboxConnection mailbox, OutgoingEvent ev, CancellationToken ct = default);
}
