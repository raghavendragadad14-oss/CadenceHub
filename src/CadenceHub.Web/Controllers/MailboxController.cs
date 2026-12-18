using System.Security.Cryptography;
using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Infrastructure.Email;
using CadenceHub.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

public record SentEmailRow(Guid Id, string To, string ProspectName, Guid ProspectId, bool IsLead, string Subject, EmailStatus Status, bool Automatic, DateTime? SentLocal, string? Error);

public class MailboxViewModel
{
    public MailboxConnection? Mailbox { get; init; }
    public bool MicrosoftConfigured { get; init; }
    public bool TestMailboxAllowed { get; init; }
    public List<SentEmailRow> Recent { get; init; } = [];
    public int SentThisWeek { get; init; }
    public int RepliesThisWeek { get; init; }
}

/// <summary>"My email": connect Outlook (or a test mailbox), see recent emails, and simulate replies in test mode.</summary>
public class MailboxController(AppDbContext db, EmailService email, MicrosoftIdentityClient microsoft, IClock clock, ILogger<MailboxController> logger) : AppController
{
    private const string StateCookie = "CadenceHub.OAuthState";

    public async Task<IActionResult> Index()
    {
        ViewData["ActiveNav"] = "mailbox";
        var me = UserId;
        var weekAgo = clock.UtcNow.AddDays(-7);
        return View(new MailboxViewModel
        {
            Mailbox = await email.GetMailboxAsync(me),
            MicrosoftConfigured = email.MicrosoftConfigured,
            TestMailboxAllowed = email.TestMailboxAllowed,
            Recent = await RecentAsync(me, inboundToo: false, take: 20),
            SentThisWeek = await db.EmailMessages.CountAsync(e => e.UserId == me && e.Direction == EmailDirection.Outbound && e.SentAtUtc >= weekAgo),
            RepliesThisWeek = await db.EmailMessages.CountAsync(e => e.UserId == me && e.Direction == EmailDirection.Inbound && e.SentAtUtc >= weekAgo && !e.Subject.StartsWith("Undeliverable")),
        });
    }

    [HttpPost]
    public IActionResult Connect()
    {
        if (!email.MicrosoftConfigured)
        {
            Error("Outlook isn't set up for this app yet. An admin needs to add the Microsoft app registration (see README).");
            return RedirectToAction(nameof(Index));
        }

        // The state value ties Microsoft's redirect back to this browser, so nobody else can complete the sign-in.
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        Response.Cookies.Append(StateCookie, state, new CookieOptions
        {
            HttpOnly = true,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            MaxAge = TimeSpan.FromMinutes(10),
            Path = "/Mailbox",
        });
        return Redirect(microsoft.BuildAuthorizeUrl(RedirectUri, state));
    }

    /// <summary>Microsoft sends the rep back here after they sign in and approve access.</summary>
    [HttpGet]
    public async Task<IActionResult> Callback(string? code, string? state, string? error, [FromQuery(Name = "error_description")] string? errorDescription)
    {
        var expected = Request.Cookies[StateCookie];
        Response.Cookies.Delete(StateCookie, new CookieOptions { Path = "/Mailbox" });

        if (error is not null)
        {
            logger.LogWarning("Microsoft sign-in returned {Error}: {Description}", error, errorDescription);
            // Microsoft's own explanation (an AADSTS code and sentence) is what tells an admin how to fix the app registration.
            var detail = string.IsNullOrWhiteSpace(errorDescription) ? error : errorDescription.Split('\n')[0].Trim();
            Error(error == "access_denied" ? "Outlook wasn't connected: access was declined." : $"Microsoft sign-in didn't finish. Microsoft said: {detail}");
        }
        else if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state) || expected is null
                 || !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(state), System.Text.Encoding.UTF8.GetBytes(expected)))
        {
            Error("That sign-in link has expired. Click Connect Outlook again.");
        }
        else if (await TryRunAsync(() => email.ConnectMicrosoftAsync(UserId, code, RedirectUri)))
        {
            Success("Outlook connected. Emails will now be sent from your mailbox, and replies are checked every 2 minutes.");
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> ConnectTest()
    {
        if (await TryRunAsync(() => email.ConnectTestMailboxAsync(UserId)))
        {
            Success("Test mailbox connected. Emails are only stored in the app; use Test outbox to simulate replies.");
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Disconnect()
    {
        await email.DisconnectAsync(UserId);
        Success("Mailbox disconnected. Past emails stay on the timeline.");
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Emails sent from a test mailbox, with buttons to pretend the prospect replied or the email bounced.</summary>
    public async Task<IActionResult> TestOutbox()
    {
        ViewData["ActiveNav"] = "mailbox";
        var mailbox = await email.GetMailboxAsync(UserId);
        if (mailbox?.Provider != MailProviderKind.TestMailbox)
        {
            return RedirectToAction(nameof(Index));
        }

        return View(await RecentAsync(UserId, inboundToo: true, take: 100, mailboxId: mailbox.Id));
    }

    [HttpPost]
    public async Task<IActionResult> Simulate(Guid id, string kind, string? text)
    {
        var mailbox = await email.GetMailboxAsync(UserId);
        var original = await db.EmailMessages.AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == id && e.UserId == UserId && e.Direction == EmailDirection.Outbound && e.Status == EmailStatus.Sent);
        if (mailbox is not { Provider: MailProviderKind.TestMailbox, Status: MailboxStatus.Connected } || original is null || original.MailboxId != mailbox.Id)
        {
            Error("Only emails from your connected test mailbox, not yet answered, can be simulated.");
            return RedirectToAction(nameof(TestOutbox));
        }

        var bounce = kind == "bounce";
        var mail = new ReceivedMail(
            "test-in-" + Guid.NewGuid().ToString("N"),
            original.ConversationId,
            null,
            bounce ? "postmaster@test.cadencehub.local" : original.ToAddress,
            bounce ? "Mail Delivery System" : null,
            (bounce ? "Undeliverable: " : "RE: ") + original.Subject,
            bounce ? "Delivery has failed to these recipients." : (string.IsNullOrWhiteSpace(text) ? "Thanks for reaching out. Can we talk on Thursday?" : text.Trim()),
            clock.UtcNow);
        await TryRunAsync(async () =>
        {
            await email.RecordInboundAsync(mailbox, mail);
            Success(bounce ? "Bounce recorded. The prospect's cadence is paused." : "Reply recorded. The prospect left the cadence and you have a follow-up task.");
        });
        return RedirectToAction(nameof(TestOutbox));
    }

    private string RedirectUri => Url.Action(nameof(Callback), "Mailbox", null, Request.Scheme)!;

    private async Task<List<SentEmailRow>> RecentAsync(Guid me, bool inboundToo, int take, Guid? mailboxId = null) =>
        (await db.EmailMessages.AsNoTracking()
            .Where(e => e.UserId == me && (inboundToo || e.Direction == EmailDirection.Outbound) && (mailboxId == null || e.MailboxId == mailboxId))
            .OrderByDescending(e => e.CreatedAtUtc).Take(take)
            .Select(e => new
            {
                e.Id, e.Direction, e.ToAddress, e.FromAddress, e.Subject, e.Status, e.SentAutomatically, e.SentAtUtc, e.CreatedAtUtc, e.Error, e.LeadId, e.ContactId,
                LeadName = e.LeadId != null ? db.Leads.Where(l => l.Id == e.LeadId).Select(l => (l.FirstName + " " + l.LastName).Trim()).FirstOrDefault() : null,
                ContactName = e.ContactId != null ? db.Contacts.Where(c => c.Id == e.ContactId).Select(c => (c.FirstName + " " + c.LastName).Trim()).FirstOrDefault() : null,
            })
            .ToListAsync())
        .Select(e => new SentEmailRow(
            e.Id,
            e.Direction == EmailDirection.Inbound ? "From " + e.FromAddress : e.ToAddress,
            e.LeadName ?? e.ContactName ?? "",
            (e.LeadId ?? e.ContactId) ?? Guid.Empty,
            e.LeadId != null,
            e.Subject,
            e.Status,
            e.SentAutomatically,
            User.ToLocal(e.SentAtUtc ?? e.CreatedAtUtc),
            e.Error))
        .ToList();
}
