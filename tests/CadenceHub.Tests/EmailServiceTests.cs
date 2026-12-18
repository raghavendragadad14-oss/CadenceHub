using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Cadences;
using CadenceHub.Infrastructure.Email;
using CadenceHub.Infrastructure.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CadenceHub.Tests;

/// <summary>Stands in for Outlook: records what was sent and returns canned inbox messages.</summary>
public sealed class FakeOutlook : IMailProvider
{
    public MailProviderKind Kind => MailProviderKind.Microsoft365;
    public List<OutgoingMail> Sent { get; } = [];
    public List<ReceivedMail> Inbox { get; } = [];
    public MailProviderException? FailWith { get; set; }

    public Task<SentMail> SendAsync(MailboxConnection mailbox, OutgoingMail mail, CancellationToken ct = default)
    {
        if (FailWith is not null) throw FailWith;
        Sent.Add(mail);
        return Task.FromResult(new SentMail("msg-" + Sent.Count, "conv-" + Sent.Count, null));
    }

    public Task<IReadOnlyList<ReceivedMail>> GetReceivedAsync(MailboxConnection mailbox, DateTime sinceUtc, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ReceivedMail>>(Inbox.Where(m => m.ReceivedAtUtc >= sinceUtc).ToList());

    public List<OutgoingEvent> Events { get; } = [];
    public List<BusyTime> Busy { get; } = [];
    public List<string> Cancelled { get; } = [];

    public Task<string?> CreateEventAsync(MailboxConnection mailbox, OutgoingEvent ev, CancellationToken ct = default)
    {
        if (FailWith is not null) throw FailWith;
        Events.Add(ev);
        return Task.FromResult<string?>("event-" + Events.Count);
    }

    public Task<IReadOnlyList<BusyTime>> GetBusyAsync(MailboxConnection mailbox, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default)
    {
        if (FailWith is not null) throw FailWith;
        return Task.FromResult<IReadOnlyList<BusyTime>>(Busy.Where(b => b.EndUtc > fromUtc && b.StartUtc < toUtc).ToList());
    }

    public Task CancelEventAsync(MailboxConnection mailbox, string eventId, string? comment, CancellationToken ct = default)
    {
        Cancelled.Add(eventId);
        return Task.CompletedTask;
    }
}

sealed class NoHttp : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => throw new InvalidOperationException("No network in unit tests.");
}

public sealed class EmailTestDb : IDisposable
{
    public EmailTestDb()
    {
        T = new TestDb();
        T.Db.Users.Add(new AppUser { Id = T.UserId, UserName = "rep@x.com", Email = "rep@x.com", FirstName = "Ravi", LastName = "Kumar" });
        T.Db.SaveChanges();
        Microsoft = new MicrosoftIdentityClient(new NoHttp(), Options.Create(new MicrosoftOptions()),
            new EphemeralDataProtectionProvider(), new MemoryCache(new MemoryCacheOptions()), NullLogger<MicrosoftIdentityClient>.Instance);
        Email = new EmailService(T.Db, [Outlook, new TestMailProvider()], Microsoft, T.Engine, T.Clock,
            Options.Create(new EmailOptions { AllowTestMailbox = true }), NullLogger<EmailService>.Instance);
    }

    public TestDb T { get; }
    public FakeOutlook Outlook { get; } = new();
    public MicrosoftIdentityClient Microsoft { get; }
    public EmailService Email { get; }

    public MailboxConnection ConnectOutlook()
    {
        var mailbox = new MailboxConnection
        {
            UserId = T.UserId, Provider = MailProviderKind.Microsoft365, EmailAddress = "rep@x.com",
            Status = MailboxStatus.Connected, ConnectedAtUtc = T.Clock.UtcNow, LastSyncedAtUtc = T.Clock.UtcNow,
        };
        T.Db.MailboxConnections.Add(mailbox);
        T.Db.SaveChanges();
        return mailbox;
    }

    /// <summary>A lead in an active cadence whose first step is an email from a template.</summary>
    public (Lead Lead, CadenceEnrollment Enrollment) EnrolledLead(bool autoSend, string email = "priya@nexa.com")
    {
        var template = new Template { Kind = TemplateKind.Email, Name = "Intro", Subject = "Hi {FirstName}", Body = "About {Company}, {Sender.FirstName}", OwnerId = T.UserId };
        T.Db.Templates.Add(template);
        var cadence = T.AddCadence(CadenceStatus.Active, (StepType.Email, 0), (StepType.Call, 1));
        cadence.Steps.Single(s => s.Order == 1).TemplateId = template.Id;
        cadence.Steps.Single(s => s.Order == 1).AutoSend = autoSend;
        T.Db.SaveChanges();
        var lead = T.AddLead(email: email);
        T.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(lead.Id)], T.UserId).GetAwaiter().GetResult();
        return (lead, T.Db.CadenceEnrollments.Single(e => e.LeadId == lead.Id));
    }

    public void Dispose() => T.Dispose();
}

public class EmailServiceTests
{
    [Fact]
    public async Task Sending_needs_a_connected_mailbox()
    {
        using var e = new EmailTestDb();
        var lead = e.T.AddLead(email: "p@x.com");

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            e.Email.SendToProspectAsync(new EmailSendRequest(e.T.UserId, lead.Id, null, "Hi", "Body")));
        Assert.Contains("Connect your mailbox", ex.Message);
    }

    [Fact]
    public async Task One_off_email_is_sent_stored_and_logged()
    {
        using var e = new EmailTestDb();
        e.ConnectOutlook();
        var lead = e.T.AddLead(email: "p@x.com");

        var msg = await e.Email.SendToProspectAsync(new EmailSendRequest(e.T.UserId, lead.Id, null, "Hello", "Line one\nLine <two>"));

        Assert.Equal(EmailStatus.Sent, msg.Status);
        Assert.Equal("conv-1", msg.ConversationId);
        var sent = Assert.Single(e.Outlook.Sent);
        Assert.Equal("p@x.com", sent.ToAddress);
        Assert.Contains("Line one<br>Line &lt;two&gt;", sent.BodyHtml);
        Assert.Contains(e.T.Db.Activities, a => a.LeadId == lead.Id && a.Type == ActivityType.Email && a.Subject == "Hello");
    }

    [Fact]
    public async Task Opted_out_prospects_are_never_emailed()
    {
        using var e = new EmailTestDb();
        e.ConnectOutlook();
        var lead = e.T.AddLead(email: "p@x.com");
        lead.EmailOptOut = true;
        await e.T.Db.SaveChangesAsync();

        await Assert.ThrowsAsync<BusinessRuleException>(() => e.Email.SendToProspectAsync(new EmailSendRequest(e.T.UserId, lead.Id, null, "Hi", "Body")));
        Assert.Empty(e.Outlook.Sent);
        Assert.Empty(e.T.Db.EmailMessages);
    }

    [Fact]
    public async Task Sending_a_step_email_completes_the_step()
    {
        using var e = new EmailTestDb();
        e.ConnectOutlook();
        var (lead, enrollment) = e.EnrolledLead(autoSend: false);
        var task = e.T.OpenTask(enrollment.Id);

        await e.Email.SendToProspectAsync(new EmailSendRequest(e.T.UserId, lead.Id, null, "Hi Priya", "Body", task.Id));

        Assert.Equal(StepTaskStatus.Completed, task.Status);
        Assert.Equal(StepType.Call, e.T.OpenTask(enrollment.Id).Type);
        Assert.Equal(task.Id, e.T.Db.EmailMessages.Single().StepTaskId);
    }

    [Fact]
    public async Task Auto_send_sends_only_due_steps_marked_automatic()
    {
        using var e = new EmailTestDb();
        e.ConnectOutlook();
        var (_, auto) = e.EnrolledLead(autoSend: true, email: "a@x.com");
        var (_, manual) = e.EnrolledLead(autoSend: false, email: "b@x.com");

        Assert.Equal(1, await e.Email.AutoSendDueAsync());

        var sent = Assert.Single(e.Outlook.Sent);
        Assert.Equal("a@x.com", sent.ToAddress);
        Assert.Equal("Hi Priya", sent.Subject);           // merge fields filled in
        Assert.Contains("About Nexa, Ravi", sent.BodyHtml);
        Assert.True(e.T.Db.EmailMessages.Single().SentAutomatically);
        Assert.Equal(0, await e.Email.AutoSendDueAsync()); // nothing left to send
        Assert.Equal(StepType.Email, e.T.OpenTask(manual.Id).Type);
        Assert.Equal(StepType.Call, e.T.OpenTask(auto.Id).Type);
    }

    [Fact]
    public async Task Auto_send_waits_when_the_rep_has_no_mailbox()
    {
        using var e = new EmailTestDb();
        e.EnrolledLead(autoSend: true);

        Assert.Equal(0, await e.Email.AutoSendDueAsync());
    }

    [Fact]
    public async Task A_reply_ends_the_cadence_and_creates_a_follow_up_task()
    {
        using var e = new EmailTestDb();
        var mailbox = e.ConnectOutlook();
        var (lead, enrollment) = e.EnrolledLead(autoSend: true);
        await e.Email.AutoSendDueAsync();

        var handled = await e.Email.RecordInboundAsync(mailbox, new ReceivedMail("in-1", "conv-1", null, "priya@nexa.com", "Priya", "RE: Hi Priya", "Sounds good, call me", e.T.Clock.UtcNow));

        Assert.True(handled);
        e.T.Db.ChangeTracker.Clear();
        var enr = e.T.Db.CadenceEnrollments.Single(x => x.Id == enrollment.Id);
        Assert.Equal(EnrollmentStatus.Completed, enr.Status);
        Assert.Equal("Replied to an email", enr.EndReason);
        Assert.DoesNotContain(e.T.Db.StepTasks, t => t.EnrollmentId == enrollment.Id && t.Status == StepTaskStatus.Open);
        Assert.Equal(EmailStatus.Replied, e.T.Db.EmailMessages.Single(m => m.Direction == EmailDirection.Outbound).Status);
        Assert.Contains(e.T.Db.Activities, a => a.LeadId == lead.Id && a.Type == ActivityType.Task && a.Status == ActivityStatus.Open);
        Assert.Contains(e.T.Db.Activities, a => a.LeadId == lead.Id && a.Body == "Sounds good, call me");
    }

    [Fact]
    public async Task A_bounce_pauses_the_cadence()
    {
        using var e = new EmailTestDb();
        var mailbox = e.ConnectOutlook();
        var (_, enrollment) = e.EnrolledLead(autoSend: true);
        await e.Email.AutoSendDueAsync();

        await e.Email.RecordInboundAsync(mailbox, new ReceivedMail("in-1", "conv-1", null, "postmaster@nexa.com", null, "Undeliverable: Hi Priya", null, e.T.Clock.UtcNow));

        e.T.Db.ChangeTracker.Clear();
        Assert.Equal(EnrollmentStatus.Paused, e.T.Db.CadenceEnrollments.Single(x => x.Id == enrollment.Id).Status);
        Assert.Equal(EmailStatus.Bounced, e.T.Db.EmailMessages.Single(m => m.Direction == EmailDirection.Outbound).Status);
    }

    [Fact]
    public async Task Unrelated_and_duplicate_mail_is_ignored()
    {
        using var e = new EmailTestDb();
        var mailbox = e.ConnectOutlook();
        e.EnrolledLead(autoSend: true);
        await e.Email.AutoSendDueAsync();
        var reply = new ReceivedMail("in-1", "conv-1", null, "priya@nexa.com", null, "RE: Hi", "ok", e.T.Clock.UtcNow);

        Assert.False(await e.Email.RecordInboundAsync(mailbox, new ReceivedMail("x", "other-conv", null, "boss@company.com", null, "Lunch?", null, e.T.Clock.UtcNow)));
        Assert.True(await e.Email.RecordInboundAsync(mailbox, reply));
        Assert.False(await e.Email.RecordInboundAsync(mailbox, reply));
        Assert.Single(e.T.Db.EmailMessages, m => m.Direction == EmailDirection.Inbound);
    }

    [Fact]
    public async Task Reply_sync_reads_the_inbox_and_moves_the_watermark()
    {
        using var e = new EmailTestDb();
        e.ConnectOutlook();
        e.EnrolledLead(autoSend: true);
        await e.Email.AutoSendDueAsync();
        var later = e.T.Clock.UtcNow.AddMinutes(5);
        e.Outlook.Inbox.Add(new ReceivedMail("in-1", "conv-1", null, "priya@nexa.com", null, "RE: Hi", "Yes", later));

        Assert.Equal(1, await e.Email.SyncRepliesAsync());
        Assert.Equal(later, e.T.Db.MailboxConnections.Single().LastSyncedAtUtc);
        Assert.Equal(0, await e.Email.SyncRepliesAsync());
    }

    [Fact]
    public async Task Expired_sign_in_marks_the_mailbox_for_reconnect()
    {
        using var e = new EmailTestDb();
        var mailbox = e.ConnectOutlook();
        var lead = e.T.AddLead(email: "p@x.com");
        e.Outlook.FailWith = new MailProviderException("Your Outlook sign-in has expired.", needsReconnect: true);

        await Assert.ThrowsAsync<BusinessRuleException>(() => e.Email.SendToProspectAsync(new EmailSendRequest(e.T.UserId, lead.Id, null, "Hi", "Body")));

        Assert.Equal(MailboxStatus.NeedsReconnect, mailbox.Status);
        Assert.Equal(EmailStatus.Failed, e.T.Db.EmailMessages.Single().Status);
        Assert.Empty(e.T.Db.Activities.Where(a => a.Type == ActivityType.Email));
    }

    [Fact]
    public async Task Test_mailbox_connects_and_sends_without_leaving_the_app()
    {
        using var e = new EmailTestDb();
        var lead = e.T.AddLead(email: "p@x.com");

        var mailbox = await e.Email.ConnectTestMailboxAsync(e.T.UserId);
        var msg = await e.Email.SendToProspectAsync(new EmailSendRequest(e.T.UserId, lead.Id, null, "Hi", "Body"));

        Assert.Equal(MailProviderKind.TestMailbox, mailbox.Provider);
        Assert.Equal("rep@x.com", mailbox.EmailAddress);
        Assert.Equal(EmailStatus.Sent, msg.Status);
        Assert.Empty(e.Outlook.Sent);
    }

    [Fact]
    public async Task Missing_refresh_token_asks_the_rep_to_reconnect()
    {
        using var e = new EmailTestDb();
        var ex = await Assert.ThrowsAsync<MailProviderException>(() => e.Microsoft.GetAccessTokenAsync(new MailboxConnection()));
        Assert.True(ex.NeedsReconnect);
    }

    [Fact]
    public void Plain_text_becomes_safe_html_paragraphs()
    {
        var html = EmailService.TextToHtml("Hi <b>Priya</b>,\n\nLine 1\nLine 2");
        Assert.Contains("<p style=\"margin:0 0 12px\">Hi &lt;b&gt;Priya&lt;/b&gt;,</p>", html);
        Assert.Contains("Line 1<br>Line 2", html);
    }
}
