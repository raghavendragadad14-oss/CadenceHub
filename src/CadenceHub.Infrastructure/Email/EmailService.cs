using System.Net;
using System.Text;
using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Core.Templates;
using CadenceHub.Infrastructure.Cadences;
using CadenceHub.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CadenceHub.Infrastructure.Email;

public record EmailSendRequest(
    Guid UserId,
    Guid? LeadId,
    Guid? ContactId,
    string Subject,
    string Body,
    Guid? StepTaskId = null,
    bool Automatic = false);

/// <summary>
/// Sends prospect emails from the rep's connected mailbox, auto-sends due cadence emails,
/// and turns replies and bounces into timeline entries (a reply ends the prospect's cadence).
/// </summary>
public class EmailService(
    AppDbContext db,
    IEnumerable<IMailProvider> providers,
    MicrosoftIdentityClient microsoft,
    CadenceEngine engine,
    IClock clock,
    IOptions<EmailOptions> options,
    ILogger<EmailService> logger,
    AppUrl? appUrl = null)
{
    private const int ReplyMatchDays = 60;

    public bool MicrosoftConfigured => microsoft.IsConfigured;
    public bool TestMailboxAllowed => options.Value.AllowTestMailbox;

    public Task<MailboxConnection?> GetMailboxAsync(Guid userId, CancellationToken ct = default) =>
        db.MailboxConnections.FirstOrDefaultAsync(m => m.UserId == userId, ct);

    public Task<bool> HasConnectedMailboxAsync(Guid userId, CancellationToken ct = default) =>
        db.MailboxConnections.AnyAsync(m => m.UserId == userId && m.Status == MailboxStatus.Connected, ct);

    // ---- Connecting ----

    public async Task<MailboxConnection> ConnectTestMailboxAsync(Guid userId, CancellationToken ct = default)
    {
        if (!TestMailboxAllowed)
        {
            throw new BusinessRuleException("Test mailboxes are turned off on this server.");
        }

        var user = await db.Users.FirstAsync(u => u.Id == userId, ct);
        var mailbox = await GetOrCreateAsync(userId, ct);
        mailbox.Provider = MailProviderKind.TestMailbox;
        mailbox.EmailAddress = user.Email ?? "test@cadencehub.local";
        mailbox.DisplayName = user.FullName;
        mailbox.ProtectedRefreshToken = null;
        MarkConnected(mailbox);
        await db.SaveChangesAsync(ct);
        return mailbox;
    }

    public async Task<MailboxConnection> ConnectMicrosoftAsync(Guid userId, string code, string redirectUri, CancellationToken ct = default)
    {
        var mailbox = await GetOrCreateAsync(userId, ct);
        microsoft.Forget(mailbox);
        try
        {
            var profile = await microsoft.RedeemCodeAsync(mailbox, code, redirectUri, ct);
            mailbox.Provider = MailProviderKind.Microsoft365;
            mailbox.EmailAddress = profile.Email;
            mailbox.DisplayName = profile.DisplayName;
        }
        catch (MailProviderException ex)
        {
            throw new BusinessRuleException(ex.Message);
        }

        MarkConnected(mailbox);
        await db.SaveChangesAsync(ct);
        return mailbox;
    }

    public async Task DisconnectAsync(Guid userId, CancellationToken ct = default)
    {
        var mailbox = await GetMailboxAsync(userId, ct);
        if (mailbox is null) return;

        microsoft.Forget(mailbox);
        mailbox.Status = MailboxStatus.Disconnected;
        mailbox.LastError = null;
        await db.SaveChangesAsync(ct);
    }

    // ---- Sending ----

    public async Task<EmailMessage> SendToProspectAsync(EmailSendRequest req, CancellationToken ct = default)
    {
        var mailbox = await db.MailboxConnections.FirstOrDefaultAsync(m => m.UserId == req.UserId, ct);
        if (mailbox is not { Status: MailboxStatus.Connected })
        {
            throw new BusinessRuleException(mailbox?.Status == MailboxStatus.NeedsReconnect
                ? "Your Outlook sign-in has expired. Connect your mailbox again under My email."
                : "Connect your mailbox under My email before sending.");
        }

        var (prospect, accountId) = await LoadProspectAsync(req.LeadId, req.ContactId, ct);
        if (string.IsNullOrWhiteSpace(prospect.Email))
        {
            throw new BusinessRuleException($"{prospect.FullName} has no email address.");
        }

        if (prospect.EmailOptOut)
        {
            throw new BusinessRuleException($"{prospect.FullName} has opted out of email.");
        }

        var subject = req.Subject.Trim();
        var body = req.Body.Trim();
        if (subject.Length == 0 || body.Length == 0)
        {
            throw new BusinessRuleException("Write a subject and a message.");
        }

        Guid? enrollmentId = null;
        if (req.StepTaskId is { } taskId)
        {
            var task = await db.StepTasks.AsNoTracking()
                .Where(t => t.Id == taskId)
                .Select(t => new { t.Status, t.Type, t.EnrollmentId, Enrollment = t.Enrollment!.Status })
                .FirstOrDefaultAsync(ct) ?? throw new BusinessRuleException("That step no longer exists.");
            if (task.Status != StepTaskStatus.Open) throw new BusinessRuleException("This step has already been done.");
            if (task.Type != StepType.Email) throw new BusinessRuleException("This isn't an email step.");
            if (task.Enrollment != EnrollmentStatus.Active) throw new BusinessRuleException("This prospect is paused in the cadence.");
            enrollmentId = task.EnrollmentId;
        }

        if (subject.Length > 300) subject = subject[..300];
        var message = new EmailMessage
        {
            Direction = EmailDirection.Outbound,
            Status = EmailStatus.Sending,
            MailboxId = mailbox.Id,
            UserId = req.UserId,
            LeadId = req.LeadId,
            ContactId = req.ContactId,
            EnrollmentId = enrollmentId,
            StepTaskId = req.StepTaskId,
            FromAddress = mailbox.EmailAddress,
            ToAddress = prospect.Email.Trim(),
            Subject = subject,
            Body = body,
            SentAutomatically = req.Automatic,
        };
        db.EmailMessages.Add(message);
        await db.SaveChangesAsync(ct);

        try
        {
            var sent = await Provider(mailbox).SendAsync(mailbox, new OutgoingMail(message.ToAddress, prospect.FullName, subject, TextToHtml(body)), ct);
            message.Status = EmailStatus.Sent;
            message.SentAtUtc = clock.UtcNow;
            message.ProviderMessageId = sent.ProviderMessageId;
            message.ConversationId = sent.ConversationId;
            message.InternetMessageId = sent.InternetMessageId;
            await db.SaveChangesAsync(ct);
        }
        catch (MailProviderException ex)
        {
            message.Status = EmailStatus.Failed;
            message.Error = ex.Message;
            if (ex.NeedsReconnect)
            {
                mailbox.Status = MailboxStatus.NeedsReconnect;
                mailbox.LastError = ex.Message;
            }

            await db.SaveChangesAsync(ct);
            throw new BusinessRuleException(ex.Message);
        }

        if (req.StepTaskId is { } stepTaskId)
        {
            // Completing the step writes the timeline entry and moves the prospect on.
            await engine.CompleteTaskAsync(stepTaskId, StepOutcome.Sent, req.Automatic ? "Sent automatically" : null,
                new StepContent(subject, body), req.UserId, ct);
        }
        else
        {
            db.Activities.Add(new Activity
            {
                Type = ActivityType.Email,
                Status = ActivityStatus.Completed,
                Subject = subject,
                Body = body,
                Outcome = StepOutcome.Sent,
                OccurredAtUtc = clock.UtcNow,
                LeadId = req.LeadId,
                ContactId = req.ContactId,
                AccountId = accountId,
                OwnerId = req.UserId,
            });
            await db.SaveChangesAsync(ct);
        }

        return message;
    }

    /// <summary>Sends due email steps marked "send automatically" from each rep's connected mailbox.</summary>
    public async Task<int> AutoSendDueAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var due = await db.StepTasks.AsNoTracking()
            .Where(t => t.Status == StepTaskStatus.Open && t.Type == StepType.Email && t.DueAtUtc <= now
                        && t.Step!.AutoSend && t.Step.TemplateId != null
                        && t.Enrollment!.Status == EnrollmentStatus.Active
                        && t.Enrollment.Cadence!.Status == CadenceStatus.Active
                        && db.MailboxConnections.Any(m => m.UserId == t.AssignedToId && m.Status == MailboxStatus.Connected)
                        && (t.Enrollment.Lead != null
                            ? t.Enrollment.Lead.Email != null && !t.Enrollment.Lead.EmailOptOut
                            : t.Enrollment.Contact!.Email != null && !t.Enrollment.Contact.EmailOptOut))
            .OrderBy(t => t.DueAtUtc)
            .Select(t => new { t.Id, t.AssignedToId, t.Enrollment!.LeadId, t.Enrollment.ContactId, t.Step!.Template!.Subject, t.Step.Template.Body })
            .Take(options.Value.AutoSendBatchSize)
            .ToListAsync(ct);

        var sent = 0;
        foreach (var t in due)
        {
            try
            {
                var values = await MergeValuesAsync(t.AssignedToId, t.LeadId, t.ContactId, ct);
                if (MergeFields.FindUnknown(t.Subject, values).Concat(MergeFields.FindUnknown(t.Body, values)).FirstOrDefault() is { } missing)
                {
                    // E.g. {Sender.BookingLink} when the rep has no booking page: never send the raw field.
                    logger.LogWarning("Auto-send skipped for step task {TaskId}: merge field {Field} has no value", t.Id, missing);
                    continue;
                }

                await SendToProspectAsync(new EmailSendRequest(
                    t.AssignedToId, t.LeadId, t.ContactId,
                    MergeFields.Render(t.Subject, values), MergeFields.Render(t.Body, values),
                    t.Id, Automatic: true), ct);
                sent++;
            }
            catch (BusinessRuleException ex)
            {
                // Left in the rep's work queue; the reason is on the failed email record.
                logger.LogWarning("Auto-send skipped for step task {TaskId}: {Reason}", t.Id, ex.Message);
            }

            db.ChangeTracker.Clear();
        }

        if (sent > 0) logger.LogInformation("Auto-sent {Count} cadence emails", sent);
        return sent;
    }

    /// <summary>Merge field values for an email from <paramref name="userId"/> to a prospect.</summary>
    public async Task<Dictionary<string, string>> MergeValuesAsync(Guid userId, Guid? leadId, Guid? contactId, CancellationToken ct = default)
    {
        var (prospect, _) = await LoadProspectAsync(leadId, contactId, ct);
        var company = prospect is Lead l ? l.Company
            : await db.Contacts.Where(c => c.Id == prospect.Id).Select(c => c.Account != null ? c.Account.Name : null).FirstOrDefaultAsync(ct);
        var sender = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, ct);
        var mailbox = await db.MailboxConnections.AsNoTracking().FirstOrDefaultAsync(m => m.UserId == userId, ct);
        return MergeFields.BuildValues(prospect, company, sender.FirstName, sender.FullName, mailbox?.EmailAddress ?? sender.Email,
            await BookingLinkAsync(userId, ct));
    }

    /// <summary>The rep's booking page link, or null when they have no active page.</summary>
    public async Task<string?> BookingLinkAsync(Guid userId, CancellationToken ct = default) =>
        await db.BookingPages.AsNoTracking().Where(p => p.OwnerId == userId && p.IsActive).Select(p => p.Slug).FirstOrDefaultAsync(ct)
            is { } slug ? (appUrl?.Base ?? "") + "/book/" + slug : null;

    // ---- Replies and bounces ----

    /// <summary>Checks every connected Outlook mailbox for replies. Run by a background job.</summary>
    public async Task<int> SyncRepliesAsync(CancellationToken ct = default)
    {
        var ids = await db.MailboxConnections
            .Where(m => m.Status == MailboxStatus.Connected && m.Provider == MailProviderKind.Microsoft365)
            .Select(m => m.Id).ToListAsync(ct);

        var handled = 0;
        foreach (var id in ids)
        {
            db.ChangeTracker.Clear();
            var mailbox = await db.MailboxConnections.FirstAsync(m => m.Id == id, ct);
            var since = mailbox.LastSyncedAtUtc ?? mailbox.ConnectedAtUtc;
            try
            {
                var received = await Provider(mailbox).GetReceivedAsync(mailbox, since, ct);
                foreach (var mail in received)
                {
                    if (await RecordInboundAsync(mailbox, mail, ct)) handled++;
                }

                mailbox.LastSyncedAtUtc = received.Count > 0 ? received.Max(r => r.ReceivedAtUtc) : since;
                await db.SaveChangesAsync(ct);
            }
            catch (MailProviderException ex)
            {
                logger.LogWarning("Reply check failed for mailbox {MailboxId}: {Reason}", id, ex.Message);
                if (ex.NeedsReconnect)
                {
                    mailbox.Status = MailboxStatus.NeedsReconnect;
                    mailbox.LastError = ex.Message;
                    await db.SaveChangesAsync(ct);
                }
            }
        }

        return handled;
    }

    /// <summary>
    /// Matches an inbox message to an email we sent. A reply is logged on the timeline, ends the
    /// prospect's cadence and creates a follow-up task; a bounce pauses the cadence. Other mail is ignored.
    /// </summary>
    public async Task<bool> RecordInboundAsync(MailboxConnection mailbox, ReceivedMail mail, CancellationToken ct = default)
    {
        if (await db.EmailMessages.AnyAsync(e => e.MailboxId == mailbox.Id && e.ProviderMessageId == mail.ProviderMessageId, ct))
        {
            return false;
        }

        var outbound = db.EmailMessages.Where(e => e.MailboxId == mailbox.Id && e.Direction == EmailDirection.Outbound && e.SentAtUtc != null);
        EmailMessage? original = null;
        if (mail.ConversationId is not null)
        {
            original = await outbound.Where(e => e.ConversationId == mail.ConversationId).OrderByDescending(e => e.SentAtUtc).FirstOrDefaultAsync(ct);
        }

        if (original is null && !mail.IsUndeliverable && mail.FromAddress.Length > 0)
        {
            var cutoff = mail.ReceivedAtUtc.AddDays(-ReplyMatchDays);
            original = await outbound.Where(e => e.ToAddress == mail.FromAddress && e.SentAtUtc >= cutoff)
                .OrderByDescending(e => e.SentAtUtc).FirstOrDefaultAsync(ct);
        }

        if (original is null)
        {
            return false; // Not about a prospect email: leave the rep's own mail alone.
        }

        var (prospect, accountId) = await LoadProspectAsync(original.LeadId, original.ContactId, ct);
        db.EmailMessages.Add(new EmailMessage
        {
            Direction = EmailDirection.Inbound,
            Status = EmailStatus.Received,
            MailboxId = mailbox.Id,
            UserId = mailbox.UserId,
            LeadId = original.LeadId,
            ContactId = original.ContactId,
            EnrollmentId = original.EnrollmentId,
            InReplyToId = original.Id,
            FromAddress = Truncate(mail.FromAddress, 256),
            ToAddress = Truncate(mailbox.EmailAddress, 256),
            Subject = Truncate(mail.Subject.Length > 0 ? mail.Subject : "(no subject)", 300),
            Body = mail.BodyPreview,
            ProviderMessageId = mail.ProviderMessageId,
            ConversationId = mail.ConversationId,
            InternetMessageId = mail.InternetMessageId,
            SentAtUtc = mail.ReceivedAtUtc,
        });

        var live = await db.CadenceEnrollments
            .Where(e => (original.LeadId != null && e.LeadId == original.LeadId) || (original.ContactId != null && e.ContactId == original.ContactId))
            .Where(e => e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused)
            .Select(e => new { e.Id, e.Status })
            .FirstOrDefaultAsync(ct);

        if (mail.IsUndeliverable)
        {
            original.Status = EmailStatus.Bounced;
            AddActivity(prospect, accountId, mailbox.UserId, ActivityType.Email, ActivityStatus.Completed,
                $"Email bounced: {original.Subject}", $"Couldn't deliver to {original.ToAddress}. Check the address.", mail.ReceivedAtUtc);
            await db.SaveChangesAsync(ct);
            if (live is { Status: EnrollmentStatus.Active })
            {
                await engine.PauseAsync(live.Id, mailbox.UserId, ct);
            }

            return true;
        }

        original.Status = EmailStatus.Replied;
        original.RepliedAtUtc = mail.ReceivedAtUtc;
        AddActivity(prospect, accountId, mailbox.UserId, ActivityType.Email, ActivityStatus.Completed,
            $"Reply from {prospect.FullName}: {Truncate(mail.Subject, 240)}", mail.BodyPreview, mail.ReceivedAtUtc);
        AddActivity(prospect, accountId, mailbox.UserId, ActivityType.Task, ActivityStatus.Open,
            $"Follow up on {prospect.FullName}'s reply", null, clock.UtcNow, dueUtc: clock.UtcNow);
        await db.SaveChangesAsync(ct);

        if (live is not null)
        {
            await engine.EndEarlyAsync(live.Id, "Replied to an email", mailbox.UserId, ct);
        }

        return true;
    }

    // ---- Calendar ----

    /// <summary>Sends an Outlook meeting invite to the prospect from the rep's mailbox.</summary>
    public async Task SendMeetingInviteAsync(Guid userId, Guid? leadId, Guid? contactId, string subject, string? body,
        DateTime startUtc, DateTime endUtc, CancellationToken ct = default)
    {
        var mailbox = await db.MailboxConnections.FirstOrDefaultAsync(m => m.UserId == userId && m.Status == MailboxStatus.Connected, ct)
            ?? throw new BusinessRuleException("Connect your mailbox under My email to send invites.");
        var (prospect, _) = await LoadProspectAsync(leadId, contactId, ct);
        if (string.IsNullOrWhiteSpace(prospect.Email))
        {
            throw new BusinessRuleException($"{prospect.FullName} has no email address for the invite.");
        }

        try
        {
            await Provider(mailbox).CreateEventAsync(mailbox, new OutgoingEvent(subject, body, startUtc, endUtc, prospect.Email, prospect.FullName), ct);
            await db.SaveChangesAsync(ct);
        }
        catch (MailProviderException ex)
        {
            if (ex.NeedsReconnect)
            {
                mailbox.Status = MailboxStatus.NeedsReconnect;
                mailbox.LastError = ex.Message;
                await db.SaveChangesAsync(ct);
            }

            throw new BusinessRuleException(ex.Message);
        }
    }

    // ---- Helpers ----

    /// <summary>Turns the plain text a rep writes into simple HTML: paragraphs and line breaks, everything else encoded.</summary>
    public static string TextToHtml(string text)
    {
        var html = new StringBuilder("<div style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px;line-height:1.5\">");
        var paragraphs = text.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        foreach (var p in paragraphs)
        {
            html.Append("<p style=\"margin:0 0 12px\">")
                .Append(string.Join("<br>", p.Split('\n').Select(WebUtility.HtmlEncode)))
                .Append("</p>");
        }

        return html.Append("</div>").ToString();
    }

    private IMailProvider Provider(MailboxConnection mailbox) =>
        providers.FirstOrDefault(p => p.Kind == mailbox.Provider)
        ?? throw new MailProviderException($"No mail provider for {mailbox.Provider}.");

    private async Task<MailboxConnection> GetOrCreateAsync(Guid userId, CancellationToken ct)
    {
        var mailbox = await db.MailboxConnections.FirstOrDefaultAsync(m => m.UserId == userId, ct);
        if (mailbox is null)
        {
            mailbox = new MailboxConnection { UserId = userId };
            db.MailboxConnections.Add(mailbox);
        }

        return mailbox;
    }

    private void MarkConnected(MailboxConnection mailbox)
    {
        mailbox.Status = MailboxStatus.Connected;
        mailbox.LastError = null;
        mailbox.ConnectedAtUtc = clock.UtcNow;
        mailbox.LastSyncedAtUtc = clock.UtcNow;
    }

    private async Task<(ProspectBase Prospect, Guid? AccountId)> LoadProspectAsync(Guid? leadId, Guid? contactId, CancellationToken ct)
    {
        if (leadId is { } lid)
        {
            var lead = await db.Leads.FirstOrDefaultAsync(l => l.Id == lid, ct) ?? throw new BusinessRuleException("That lead no longer exists.");
            return (lead, null);
        }

        if (contactId is { } cid)
        {
            var contact = await db.Contacts.FirstOrDefaultAsync(c => c.Id == cid, ct) ?? throw new BusinessRuleException("That contact no longer exists.");
            return (contact, contact.AccountId);
        }

        throw new BusinessRuleException("Choose who to email.");
    }

    private void AddActivity(ProspectBase prospect, Guid? accountId, Guid ownerId, ActivityType type, ActivityStatus status,
        string subject, string? body, DateTime occurredUtc, DateTime? dueUtc = null) =>
        db.Activities.Add(new Activity
        {
            Type = type,
            Status = status,
            Subject = Truncate(subject, 300),
            Body = body,
            OccurredAtUtc = occurredUtc,
            DueAtUtc = dueUtc,
            LeadId = prospect is Lead ? prospect.Id : null,
            ContactId = prospect is Contact ? prospect.Id : null,
            AccountId = accountId,
            OwnerId = ownerId,
        });

    private static string Truncate(string s, int max) => s.Length > max ? s[..max] : s;
}

/// <summary>Hangfire entry points.</summary>
public class EmailJobs(EmailService email)
{
    public Task<int> AutoSendAsync() => email.AutoSendDueAsync();
    public Task<int> SyncRepliesAsync() => email.SyncRepliesAsync();
}
