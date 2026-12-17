using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Cadences;
using CadenceHub.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CadenceHub.Infrastructure.Calls;

public record CallStartRequest(Guid UserId, Guid? LeadId, Guid? ContactId, string Number, Guid? StepTaskId = null);

public record CallSetup(TelephonyProviderKind? Provider, string? AgentNumber, bool RecordCalls)
{
    public bool IsAvailable => Provider is not null;
    public bool IsReady => Provider is not null && AgentNumber is not null;
}

/// <summary>Click-to-call: starts calls, tracks them, logs them to the timeline and the cadence.</summary>
public class CallService(
    AppDbContext db,
    IEnumerable<ITelephonyProvider> providers,
    CadenceEngine engine,
    IClock clock,
    IOptions<TelephonyOptions> options,
    IOptions<TwilioOptions> twilio,
    ILogger<CallService> log)
{
    /// <summary>A call the provider still calls "live" after this long has been lost track of.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(4);

    /// <summary>Ended one-off calls nobody logged are logged automatically after this long.</summary>
    public static readonly TimeSpan AutoLogAfter = TimeSpan.FromMinutes(15);

    public static readonly StepOutcome[] Outcomes = [StepOutcome.Connected, StepOutcome.LeftVoicemail, StepOutcome.NoAnswer, StepOutcome.WrongNumber];

    public TelephonyProviderKind? ActiveProvider => options.Value.Provider.Trim().ToLowerInvariant() switch
    {
        "twilio" when twilio.Value.IsConfigured => TelephonyProviderKind.Twilio,
        "test" => TelephonyProviderKind.Test,
        _ => null,
    };

    public async Task<CallSetup> GetSetupAsync(Guid userId, CancellationToken ct = default)
    {
        var number = await db.Users.Where(u => u.Id == userId).Select(u => u.PhoneNumber).FirstOrDefaultAsync(ct);
        return new CallSetup(ActiveProvider, string.IsNullOrWhiteSpace(number) ? null : number, options.Value.RecordCalls);
    }

    /// <summary>Saves the phone the rep wants rung for their calls. Empty clears it.</summary>
    public async Task<string?> SetAgentNumberAsync(Guid userId, string? number, CancellationToken ct = default)
    {
        string? e164 = null;
        if (!string.IsNullOrWhiteSpace(number))
        {
            e164 = Normalize(number) ?? throw new BusinessRuleException("That doesn't look like a phone number. Include the country code, e.g. +91 98200 12345.");
        }

        var user = await db.Users.FirstAsync(u => u.Id == userId, ct);
        user.PhoneNumber = e164;
        user.PhoneNumberConfirmed = false;
        await db.SaveChangesAsync(ct);
        return e164;
    }

    public string? Normalize(string? number) => PhoneNumbers.ToE164(number, options.Value.DefaultCountryCode);

    public async Task<PhoneCall> StartAsync(CallStartRequest req, CancellationToken ct = default)
    {
        var provider = Provider() ?? throw new BusinessRuleException("Calling isn't set up on this server yet. Ask an admin to connect Twilio.");
        var setup = await GetSetupAsync(req.UserId, ct);
        if (setup.AgentNumber is null)
        {
            throw new BusinessRuleException("Add the phone number we should ring for you under My calls first.");
        }

        string to;
        Guid? leadId = req.LeadId, contactId = req.ContactId;
        if (req.LeadId is not null || req.ContactId is not null)
        {
            ProspectBase prospect = req.LeadId is { } l ? await db.Leads.FirstOrDefaultAsync(x => x.Id == l, ct) ?? throw new BusinessRuleException("That lead no longer exists.")
                : await db.Contacts.FirstOrDefaultAsync(x => x.Id == req.ContactId, ct) ?? throw new BusinessRuleException("That contact no longer exists.");
            if (prospect.DoNotCall)
            {
                throw new BusinessRuleException($"{prospect.FullName} is marked Do not call.");
            }

            // From a record, only the prospect's own numbers can be dialled.
            var allowed = new[] { prospect.Phone, prospect.MobilePhone }.Select(Normalize).Where(n => n is not null).ToList();
            to = Normalize(req.Number) ?? "";
            if (!allowed.Contains(to))
            {
                throw new BusinessRuleException($"Pick one of {prospect.FullName}'s phone numbers.");
            }
        }
        else
        {
            // Dialer pad: any number, linked to the lead or contact it belongs to.
            if (req.StepTaskId is not null) throw new BusinessRuleException("Call steps are called from the work queue.");
            to = Normalize(req.Number) ?? throw new BusinessRuleException("That doesn't look like a phone number.");
            var matches = await FindByNumberAsync(to, ct);
            if (matches.FirstOrDefault(m => m.DoNotCall) is { } blocked)
            {
                throw new BusinessRuleException($"This number belongs to {blocked.FullName}, who is marked Do not call.");
            }

            leadId = matches.OfType<Lead>().Select(m => (Guid?)m.Id).FirstOrDefault();
            contactId = leadId is null ? matches.OfType<Contact>().Select(m => (Guid?)m.Id).FirstOrDefault() : null;
        }

        if (!CountryAllowed(to))
        {
            throw new BusinessRuleException("Calls to this country aren't allowed. Ask an admin if you need it.");
        }

        if (req.StepTaskId is { } taskId)
        {
            var task = await db.StepTasks.AsNoTracking().Where(t => t.Id == taskId)
                .Select(t => new { t.Status, t.Type, Enrollment = t.Enrollment!.Status, t.Enrollment.LeadId, t.Enrollment.ContactId })
                .FirstOrDefaultAsync(ct) ?? throw new BusinessRuleException("That step no longer exists.");
            if (task.Status != StepTaskStatus.Open) throw new BusinessRuleException("This step has already been done.");
            if (task.Type != StepType.Call) throw new BusinessRuleException("This isn't a call step.");
            if (task.Enrollment != EnrollmentStatus.Active) throw new BusinessRuleException("This prospect is paused in the cadence.");
            if (task.LeadId != req.LeadId || task.ContactId != req.ContactId) throw new BusinessRuleException("This step is for someone else.");
        }

        var since = clock.UtcNow - GiveUpAfter;
        var live = await db.PhoneCalls.Where(x => x.UserId == req.UserId && x.StartedAtUtc > since
                && x.Status != CallStatus.Completed && x.Status != CallStatus.NoAnswer && x.Status != CallStatus.Busy
                && x.Status != CallStatus.Failed && x.Status != CallStatus.RepMissed)
            .ToListAsync(ct);
        foreach (var other in live) await RefreshAsync(other, ct);
        if (live.Any(x => !x.Status.IsFinal()))
        {
            throw new BusinessRuleException("You're already on a call. Hang up that one first.");
        }

        var call = new PhoneCall
        {
            UserId = req.UserId,
            LeadId = leadId,
            ContactId = contactId,
            StepTaskId = req.StepTaskId,
            Provider = provider.Kind,
            AgentNumber = setup.AgentNumber,
            ToNumber = to,
            Status = CallStatus.CallingRep,
            StartedAtUtc = clock.UtcNow,
            Recorded = setup.RecordCalls,
        };
        db.PhoneCalls.Add(call);
        await db.SaveChangesAsync(ct);

        try
        {
            call.ProviderCallId = await provider.StartBridgeCallAsync(new BridgeCallRequest(setup.AgentNumber, to, setup.RecordCalls), ct);
        }
        catch (TelephonyException ex)
        {
            call.Status = CallStatus.Failed;
            call.EndedAtUtc = clock.UtcNow;
            call.Error = ex.Message;
            await db.SaveChangesAsync(ct);
            throw new BusinessRuleException(ex.Message);
        }

        await db.SaveChangesAsync(ct);
        log.LogInformation("Call {CallId} started by {UserId} via {Provider}", call.Id, req.UserId, provider.Kind);
        return call;
    }

    /// <summary>
    /// Leads and contacts with this number, leads first. Numbers are stored as people typed them,
    /// so candidates are found by their last four digits and then compared in full.
    /// </summary>
    public async Task<List<ProspectBase>> FindByNumberAsync(string e164, CancellationToken ct = default)
    {
        var last4 = e164[^4..];
        var leads = await db.Leads.AsNoTracking()
            .Where(x => (x.Phone != null && x.Phone.Contains(last4)) || (x.MobilePhone != null && x.MobilePhone.Contains(last4)))
            .OrderByDescending(x => x.UpdatedAtUtc ?? x.CreatedAtUtc).Take(100).ToListAsync(ct);
        var contacts = await db.Contacts.AsNoTracking()
            .Where(x => (x.Phone != null && x.Phone.Contains(last4)) || (x.MobilePhone != null && x.MobilePhone.Contains(last4)))
            .OrderByDescending(x => x.UpdatedAtUtc ?? x.CreatedAtUtc).Take(100).ToListAsync(ct);

        bool Same(ProspectBase p) => Normalize(p.Phone) == e164 || Normalize(p.MobilePhone) == e164;
        return leads.Where(Same).Cast<ProspectBase>().Concat(contacts.Where(Same)).ToList();
    }

    /// <summary>Empty AllowedCountryCodes means any country.</summary>
    public bool CountryAllowed(string e164) =>
        options.Value.AllowedCountryCodes is not { Length: > 0 } codes
        || codes.Any(c => e164.StartsWith("+" + c.Trim().TrimStart('+'), StringComparison.Ordinal));

    /// <summary>The rep's own call, with its status brought up to date.</summary>
    public async Task<PhoneCall?> GetAsync(Guid callId, Guid userId, CancellationToken ct = default)
    {
        var call = await db.PhoneCalls.FirstOrDefaultAsync(x => x.Id == callId && x.UserId == userId, ct);
        if (call is not null) await RefreshAsync(call, ct);
        return call;
    }

    public async Task RefreshAsync(PhoneCall call, CancellationToken ct = default)
    {
        if (call.Status.IsFinal()) return;

        var now = clock.UtcNow;
        if (call.ProviderCallId is null || ProviderFor(call) is not { } provider)
        {
            End(call, CallStatus.Failed, now, "Calling was turned off before this call finished.");
        }
        else
        {
            try
            {
                var status = await provider.GetStatusAsync(call.ProviderCallId, ct);
                if (status.Status == CallStatus.InProgress) call.AnsweredAtUtc ??= now;
                if (status.Status.IsFinal())
                {
                    if (status.Status == CallStatus.Completed) call.AnsweredAtUtc ??= now.AddSeconds(-status.DurationSeconds);
                    End(call, status.Status, now, null);
                    call.DurationSeconds = status.DurationSeconds;
                    call.HasRecording = status.HasRecording;
                }
                else
                {
                    call.Status = status.Status;
                }
            }
            catch (TelephonyException ex)
            {
                log.LogWarning("Couldn't refresh call {CallId}: {Message}", call.Id, ex.Message);
            }

            if (!call.Status.IsFinal() && now - call.StartedAtUtc > GiveUpAfter)
            {
                End(call, CallStatus.Failed, now, "Lost track of this call.");
            }
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<PhoneCall> HangUpAsync(Guid callId, Guid userId, CancellationToken ct = default)
    {
        var call = await db.PhoneCalls.FirstOrDefaultAsync(x => x.Id == callId && x.UserId == userId, ct)
                   ?? throw new BusinessRuleException("That call no longer exists.");
        if (!call.Status.IsFinal() && call.ProviderCallId is not null && ProviderFor(call) is { } provider)
        {
            try
            {
                await provider.HangUpAsync(call.ProviderCallId, call.Status == CallStatus.InProgress, ct);
            }
            catch (TelephonyException ex)
            {
                throw new BusinessRuleException(ex.Message);
            }
        }

        await RefreshAsync(call, ct);
        return call;
    }

    /// <summary>What the call most likely was, to preselect in the log form.</summary>
    public static StepOutcome SuggestedOutcome(CallStatus status) => status switch
    {
        CallStatus.NoAnswer or CallStatus.Busy => StepOutcome.NoAnswer,
        _ => StepOutcome.Connected,
    };

    /// <summary>
    /// Saves the outcome and notes. A call made for a cadence step completes the step;
    /// any other call gets its own timeline entry.
    /// </summary>
    public async Task LogAsync(Guid callId, Guid userId, StepOutcome outcome, string? notes, CancellationToken ct = default)
    {
        var call = await db.PhoneCalls.FirstOrDefaultAsync(x => x.Id == callId && x.UserId == userId, ct)
                   ?? throw new BusinessRuleException("That call no longer exists.");
        if (call.LoggedAtUtc is not null) throw new BusinessRuleException("This call has already been logged.");
        if (!Outcomes.Contains(outcome)) throw new BusinessRuleException("Choose how the call went.");

        await RefreshAsync(call, ct);
        if (!call.Status.IsFinal()) throw new BusinessRuleException("Hang up before logging the call.");

        notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (notes is { Length: > 4000 }) notes = notes[..4000];

        call.Outcome = outcome;
        call.Notes = notes;
        call.LoggedAtUtc = clock.UtcNow;

        var stepOpen = call.StepTaskId is { } taskId
                       && await db.StepTasks.AnyAsync(t => t.Id == taskId && t.Status == StepTaskStatus.Open, ct);
        if (stepOpen)
        {
            await db.SaveChangesAsync(ct);
            await engine.CompleteTaskAsync(call.StepTaskId!.Value, outcome, notes, null, userId, ct, call.Id);
            call.ActivityId = await db.Activities.Where(a => a.PhoneCallId == call.Id).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
        }
        else
        {
            call.ActivityId = await AddActivityAsync(call, outcome, notes, ct);
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Background job: updates live calls and logs ended one-off calls nobody logged.</summary>
    public async Task<int> SyncOpenCallsAsync(CancellationToken ct = default)
    {
        var since = clock.UtcNow - GiveUpAfter - TimeSpan.FromHours(1);
        var live = await db.PhoneCalls.Where(x => x.StartedAtUtc > since
                && x.Status != CallStatus.Completed && x.Status != CallStatus.NoAnswer && x.Status != CallStatus.Busy
                && x.Status != CallStatus.Failed && x.Status != CallStatus.RepMissed)
            .ToListAsync(ct);
        foreach (var call in live) await RefreshAsync(call, ct);

        var cutoff = clock.UtcNow - AutoLogAfter;
        var unlogged = await db.PhoneCalls.Where(x => x.LoggedAtUtc == null && x.StepTaskId == null && x.EndedAtUtc < cutoff
                                                      && (x.Status == CallStatus.Completed || x.Status == CallStatus.NoAnswer || x.Status == CallStatus.Busy))
            .Take(200).ToListAsync(ct);
        foreach (var call in unlogged)
        {
            call.Outcome = SuggestedOutcome(call.Status);
            call.LoggedAtUtc = clock.UtcNow;
            call.ActivityId = await AddActivityAsync(call, call.Outcome, null, ct);
        }

        await db.SaveChangesAsync(ct);
        return live.Count + unlogged.Count;
    }

    public async Task<RecordingStream?> OpenRecordingAsync(PhoneCall call, CancellationToken ct = default)
    {
        if (!call.HasRecording || call.ProviderCallId is null || ProviderFor(call) is not { } provider) return null;
        try
        {
            return await provider.OpenRecordingAsync(call.ProviderCallId, ct);
        }
        catch (TelephonyException ex)
        {
            log.LogWarning("Couldn't open recording for call {CallId}: {Message}", call.Id, ex.Message);
            return null;
        }
    }

    public static string FormatDuration(int seconds) =>
        seconds >= 3600 ? $"{seconds / 3600}:{seconds % 3600 / 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";

    /// <summary>Adds the call to its record's timeline. Calls to unknown numbers have no timeline.</summary>
    private async Task<Guid?> AddActivityAsync(PhoneCall call, StepOutcome outcome, string? notes, CancellationToken ct)
    {
        if (call.LeadId is null && call.ContactId is null) return null;

        var accountId = call.ContactId is { } cid
            ? await db.Contacts.Where(c => c.Id == cid).Select(c => c.AccountId).FirstOrDefaultAsync(ct)
            : null;
        var activity = new Activity
        {
            Type = ActivityType.Call,
            Status = ActivityStatus.Completed,
            Subject = $"Call · {Label(outcome)}",
            Body = notes,
            Outcome = outcome,
            OccurredAtUtc = call.StartedAtUtc,
            LeadId = call.LeadId,
            ContactId = call.ContactId,
            AccountId = accountId,
            PhoneCallId = call.Id,
            OwnerId = call.UserId,
        };
        db.Activities.Add(activity);
        return activity.Id;
    }

    private static string Label(StepOutcome o) => o switch
    {
        StepOutcome.LeftVoicemail => "Left voicemail",
        StepOutcome.NoAnswer => "No answer",
        StepOutcome.WrongNumber => "Wrong number",
        _ => "Connected",
    };

    private static void End(PhoneCall call, CallStatus status, DateTime now, string? error)
    {
        call.Status = status;
        call.EndedAtUtc ??= now;
        call.Error ??= error;
    }

    private ITelephonyProvider? Provider() =>
        ActiveProvider is { } kind ? providers.FirstOrDefault(p => p.Kind == kind) : null;

    private ITelephonyProvider? ProviderFor(PhoneCall call) => providers.FirstOrDefault(p => p.Kind == call.Provider);
}

public class CallJobs(CallService calls)
{
    public Task<int> SyncAsync() => calls.SyncOpenCallsAsync();
}
