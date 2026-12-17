using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Core.Security;
using CadenceHub.Infrastructure.Calls;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

public record CallRow(
    Guid Id, Guid? ProspectId, bool IsLead, string ProspectName, string ToNumber, DateTime StartedLocal,
    CallStatus Status, int DurationSeconds, StepOutcome Outcome, bool Logged, bool HasRecording, bool FromCadence);

public class MyCallsViewModel
{
    public CallSetup Setup { get; init; } = null!;
    public List<CallRow> Recent { get; init; } = [];
    public int CallsToday { get; init; }
    public int ConnectedThisWeek { get; init; }
    public int TalkSecondsThisWeek { get; init; }
}

/// <summary>Everything the call bar needs: who to call and which numbers.</summary>
public class CallBarModel
{
    public Guid? LeadId { get; init; }
    public Guid? ContactId { get; init; }
    public Guid? StepTaskId { get; init; }
    public string ProspectName { get; init; } = "";
    public List<(string Label, string Number)> Numbers { get; init; } = [];
    public CallSetup Setup { get; init; } = null!;

    public static List<(string, string)> NumbersOf(ProspectBase p) =>
        new[] { ("Phone", p.Phone), ("Mobile", p.MobilePhone) }
            .Where(n => !string.IsNullOrWhiteSpace(n.Item2)).Select(n => (n.Item1, n.Item2!.Trim())).ToList();
}

public class DialerViewModel
{
    public ProspectBase Prospect { get; init; } = null!;
    public bool IsLead { get; init; }
    public string RecordUrl { get; init; } = "/";
    public CallBarModel Bar { get; init; } = null!;
}

/// <summary>Click-to-call: the dialer, the call bar's JSON endpoints, My calls and recordings.</summary>
public class CallsController(AppDbContext db, CallService calls, IClock clock) : AppController
{
    public async Task<IActionResult> Index()
    {
        ViewData["ActiveNav"] = "calls";
        var me = UserId;
        var nowLocal = User.ToLocal(clock.UtcNow);
        var todayUtc = User.LocalToUtc(nowLocal.Date);
        var weekUtc = User.LocalToUtc(nowLocal.Date.AddDays(-((7 + (int)nowLocal.DayOfWeek - 1) % 7)));

        var recent = await db.PhoneCalls.AsNoTracking().Where(c => c.UserId == me)
            .OrderByDescending(c => c.StartedAtUtc).Take(50)
            .Select(c => new
            {
                c.Id, c.LeadId, c.ContactId, c.ToNumber, c.StartedAtUtc, c.Status, c.DurationSeconds, c.Outcome,
                Logged = c.LoggedAtUtc != null, c.HasRecording, FromCadence = c.StepTaskId != null,
                LeadName = db.Leads.Where(l => l.Id == c.LeadId).Select(l => l.FirstName + " " + l.LastName).FirstOrDefault(),
                ContactName = db.Contacts.Where(x => x.Id == c.ContactId).Select(x => x.FirstName + " " + x.LastName).FirstOrDefault(),
            })
            .ToListAsync();

        var week = db.PhoneCalls.Where(c => c.UserId == me && c.StartedAtUtc >= weekUtc);
        return View(new MyCallsViewModel
        {
            Setup = await calls.GetSetupAsync(me),
            Recent = recent.Select(c => new CallRow(
                c.Id, c.LeadId ?? c.ContactId, c.LeadId != null, (c.LeadId == null && c.ContactId == null ? "Unknown number" : c.LeadName ?? c.ContactName ?? "Deleted record").Trim(), c.ToNumber,
                User.ToLocal(c.StartedAtUtc), c.Status, c.DurationSeconds, c.Outcome, c.Logged, c.HasRecording, c.FromCadence)).ToList(),
            CallsToday = await db.PhoneCalls.CountAsync(c => c.UserId == me && c.StartedAtUtc >= todayUtc),
            ConnectedThisWeek = await week.CountAsync(c => c.Status == CallStatus.Completed),
            TalkSecondsThisWeek = await week.SumAsync(c => (int?)c.DurationSeconds) ?? 0,
        });
    }

    [HttpPost]
    public async Task<IActionResult> SetNumber(string? number)
    {
        if (await TryRunAsync(() => calls.SetAgentNumberAsync(UserId, number)))
        {
            Success(string.IsNullOrWhiteSpace(number) ? "Phone number removed." : "Saved. We'll ring this phone when you call.");
        }

        return RedirectToAction(nameof(Index));
    }

    /// <summary>The dialer for a one-off call from a lead or contact.</summary>
    public async Task<IActionResult> New(Guid? leadId, Guid? contactId)
    {
        ProspectBase? prospect = leadId is { } l ? await db.Leads.FindAsync(l) : contactId is { } c ? await db.Contacts.FindAsync(c) : null;
        if (prospect is null) return NotFound();

        ViewData["ActiveNav"] = leadId is null ? "contacts" : "leads";
        var recordUrl = leadId is not null ? $"/Leads/Details/{prospect.Id}" : $"/Contacts/Details/{prospect.Id}";
        return View(new DialerViewModel
        {
            Prospect = prospect,
            IsLead = leadId is not null,
            RecordUrl = recordUrl,
            Bar = new CallBarModel
            {
                LeadId = leadId, ContactId = leadId is null ? contactId : null, ProspectName = prospect.FullName,
                Numbers = CallBarModel.NumbersOf(prospect), Setup = await calls.GetSetupAsync(UserId),
            },
        });
    }

    /// <summary>For the dialer pad: is the number valid, allowed, and whose is it?</summary>
    [HttpGet]
    public async Task<IActionResult> Lookup(string? number)
    {
        var e164 = calls.Normalize(number);
        if (e164 is null) return Json(new { valid = false });

        var matches = await calls.FindByNumberAsync(e164);
        var blocked = matches.FirstOrDefault(m => m.DoNotCall);
        return Json(new
        {
            valid = true,
            e164,
            allowed = calls.CountryAllowed(e164) && blocked is null,
            reason = blocked is not null ? $"{blocked.FullName} is marked Do not call."
                : !calls.CountryAllowed(e164) ? "Calls to this country aren't allowed." : null,
            matches = matches.Take(3).Select(m => new
            {
                name = m.FullName,
                kind = m is Lead ? "Lead" : "Contact",
                url = m is Lead ? $"/Leads/Details/{m.Id}" : $"/Contacts/Details/{m.Id}",
            }),
        });
    }

    [HttpPost]
    public async Task<IActionResult> Start(Guid? leadId, Guid? contactId, Guid? stepTaskId, string? number)
    {
        try
        {
            var call = await calls.StartAsync(new CallStartRequest(UserId, leadId, contactId, number ?? "", stepTaskId));
            return Json(StatusOf(call));
        }
        catch (BusinessRuleException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpGet]
    public async Task<IActionResult> Status(Guid id)
    {
        var call = await calls.GetAsync(id, UserId);
        return call is null ? NotFound() : Json(StatusOf(call));
    }

    [HttpPost]
    public async Task<IActionResult> HangUp(Guid id)
    {
        try
        {
            return Json(StatusOf(await calls.HangUpAsync(id, UserId)));
        }
        catch (BusinessRuleException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>Logs a one-off call from the dialer.</summary>
    [HttpPost]
    public async Task<IActionResult> Log(Guid callId, StepOutcome outcome, string? notes, string? returnUrl)
    {
        if (await TryRunAsync(() => calls.LogAsync(callId, UserId, outcome, notes)))
        {
            Success("Call logged.");
            return BackOrHome(returnUrl);
        }

        return Redirect(Request.Headers.Referer.FirstOrDefault() is { } r && Url.IsLocalUrl(new Uri(r).PathAndQuery) ? new Uri(r).PathAndQuery : "/Calls");
    }

    /// <summary>Streams a recording through the app, so Twilio credentials never reach the browser.</summary>
    [HttpGet]
    public async Task<IActionResult> Recording(Guid id)
    {
        var call = await db.PhoneCalls.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
        if (call is null || (call.UserId != UserId && !User.IsInRole(Roles.Admin))) return NotFound();

        var recording = await calls.OpenRecordingAsync(call);
        return recording is null ? NotFound() : File(recording.Content, recording.ContentType, enableRangeProcessing: false);
    }

    private object StatusOf(PhoneCall call)
    {
        var seconds = call.Status.IsFinal() ? call.DurationSeconds
            : call.AnsweredAtUtc is { } a ? (int)Math.Max(0, (clock.UtcNow - a).TotalSeconds) : 0;
        return new
        {
            id = call.Id,
            status = call.Status.ToString(),
            label = call.Status.Label(),
            final = call.Status.IsFinal(),
            answered = call.AnsweredAtUtc is not null,
            seconds,
            suggested = CallService.SuggestedOutcome(call.Status).ToString(),
            error = call.Error,
        };
    }
}
