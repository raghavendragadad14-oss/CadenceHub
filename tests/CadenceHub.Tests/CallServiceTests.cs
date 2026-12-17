using System.Net;
using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Cadences;
using CadenceHub.Infrastructure.Calls;
using CadenceHub.Infrastructure.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CadenceHub.Tests;

public sealed class CallTestDb : IDisposable
{
    public const string ProspectPhone = "+91 98200 77889";
    public const string ProspectE164 = "+919820077889";

    public CallTestDb(string provider = "Test", bool record = false, string? agentNumber = "+919900011122", string[]? countries = null)
    {
        T = new TestDb();
        T.Db.Users.Add(new AppUser { Id = T.UserId, UserName = "rep@x.com", Email = "rep@x.com", FirstName = "Ravi", LastName = "Kumar", PhoneNumber = agentNumber });
        T.Db.SaveChanges();
        Provider = new TestTelephonyProvider(T.Clock);
        Calls = new CallService(T.Db, [Provider], T.Engine, T.Clock,
            Options.Create(new TelephonyOptions { Provider = provider, RecordCalls = record, AllowedCountryCodes = countries ?? [] }),
            Options.Create(new TwilioOptions()), NullLogger<CallService>.Instance);
    }

    public TestDb T { get; }
    public TestTelephonyProvider Provider { get; }
    public CallService Calls { get; }

    public Lead Lead(string phone = ProspectPhone)
    {
        var lead = T.AddLead();
        lead.Phone = phone;
        T.Db.SaveChanges();
        return lead;
    }

    public Task<PhoneCall> CallAsync(Lead lead, string? number = null, Guid? stepTaskId = null) =>
        Calls.StartAsync(new CallStartRequest(T.UserId, lead.Id, null, number ?? lead.Phone!, stepTaskId));

    /// <summary>A call typed into the dialer pad.</summary>
    public Task<PhoneCall> DialAsync(string number) =>
        Calls.StartAsync(new CallStartRequest(T.UserId, null, null, number));

    public async Task<PhoneCall> TalkAndHangUpAsync(PhoneCall call, int seconds = 30)
    {
        await AfterAsync(call, seconds);
        return await Calls.HangUpAsync(call.Id, T.UserId);
    }

    public async Task<PhoneCall> AfterAsync(PhoneCall call, int seconds)
    {
        T.Clock.UtcNow = T.Clock.UtcNow.AddSeconds(seconds);
        return (await Calls.GetAsync(call.Id, T.UserId))!;
    }

    public void Dispose() => T.Dispose();
}

public class CallServiceTests
{
    [Theory]
    [InlineData("098200 77889", "+919820077889")]
    [InlineData("+91 98200-77889", "+919820077889")]
    [InlineData("9820077889", "+919820077889")]
    [InlineData("919820077889", "+919820077889")]
    [InlineData("0044 20 7946 0000", "+442079460000")]
    [InlineData("+1 (415) 555-0100", "+14155550100")]
    [InlineData("call me", null)]
    [InlineData("123", null)]
    [InlineData("", null)]
    public void Phone_numbers_become_e164(string input, string? expected) =>
        Assert.Equal(expected, PhoneNumbers.ToE164(input, "91"));

    [Fact]
    public async Task A_call_rings_the_rep_then_the_prospect_then_connects()
    {
        using var c = new CallTestDb();
        var lead = c.Lead();

        var call = await c.CallAsync(lead);
        Assert.Equal(CallStatus.CallingRep, call.Status);
        Assert.Equal(CallTestDb.ProspectE164, call.ToNumber);
        Assert.Equal("+919900011122", call.AgentNumber);

        Assert.Equal(CallStatus.Ringing, (await c.AfterAsync(call, 4)).Status);
        Assert.Equal(CallStatus.InProgress, (await c.AfterAsync(call, 4)).Status);
        Assert.NotNull(call.AnsweredAtUtc);

        c.T.Clock.UtcNow = c.T.Clock.UtcNow.AddSeconds(61);
        call = await c.Calls.HangUpAsync(call.Id, c.T.UserId);
        Assert.Equal(CallStatus.Completed, call.Status);
        Assert.Equal(62, call.DurationSeconds);
        Assert.Equal(StepOutcome.Connected, CallService.SuggestedOutcome(call.Status));
    }

    [Fact]
    public async Task Logging_a_one_off_call_adds_it_to_the_timeline()
    {
        using var c = new CallTestDb();
        var lead = c.Lead();
        var call = await c.CallAsync(lead);
        await c.AfterAsync(call, 30);
        await c.Calls.HangUpAsync(call.Id, c.T.UserId);

        await c.Calls.LogAsync(call.Id, c.T.UserId, StepOutcome.Connected, "  Wants a demo next week  ");

        var activity = Assert.Single(c.T.Db.Activities, a => a.Type == ActivityType.Call);
        Assert.Equal(lead.Id, activity.LeadId);
        Assert.Equal("Call · Connected", activity.Subject);
        Assert.Equal("Wants a demo next week", activity.Body);
        Assert.Equal(call.Id, activity.PhoneCallId);
        Assert.Equal(activity.Id, call.ActivityId);
        await Assert.ThrowsAsync<BusinessRuleException>(() => c.Calls.LogAsync(call.Id, c.T.UserId, StepOutcome.Connected, null));
    }

    [Fact]
    public async Task A_call_step_is_completed_by_logging_the_call()
    {
        using var c = new CallTestDb();
        var cadence = c.T.AddCadence(CadenceStatus.Active, (StepType.Call, 0), (StepType.Task, 1));
        var lead = c.Lead();
        await c.T.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(lead.Id)], c.T.UserId);
        var enrollment = c.T.Db.CadenceEnrollments.Single();
        var task = c.T.OpenTask(enrollment.Id);

        var call = await c.CallAsync(lead, stepTaskId: task.Id);
        await c.AfterAsync(call, 20);
        await c.Calls.HangUpAsync(call.Id, c.T.UserId);
        await c.Calls.LogAsync(call.Id, c.T.UserId, StepOutcome.LeftVoicemail, "Left a message");

        Assert.Equal(StepTaskStatus.Completed, task.Status);
        Assert.Equal(StepOutcome.LeftVoicemail, task.Outcome);
        Assert.Equal(StepType.Task, c.T.OpenTask(enrollment.Id).Type);
        var activity = Assert.Single(c.T.Db.Activities, a => a.Type == ActivityType.Call);
        Assert.Equal(call.Id, activity.PhoneCallId);
        Assert.Equal(task.Id, activity.StepTaskId);
        Assert.Equal(activity.Id, call.ActivityId);
    }

    [Fact]
    public async Task No_answer_is_detected_and_suggested()
    {
        using var c = new CallTestDb();
        var lead = c.Lead("+91 98200 10000");
        var call = await c.CallAsync(lead);

        Assert.Equal(CallStatus.Ringing, (await c.AfterAsync(call, 10)).Status);
        call = await c.AfterAsync(call, 10);
        Assert.Equal(CallStatus.NoAnswer, call.Status);
        Assert.Equal(StepOutcome.NoAnswer, CallService.SuggestedOutcome(call.Status));
        Assert.Equal(0, call.DurationSeconds);
    }

    [Fact]
    public async Task Hanging_up_before_the_prospect_answers_is_not_connected()
    {
        using var c = new CallTestDb();
        var call = await c.CallAsync(c.Lead());
        await c.AfterAsync(call, 5);

        call = await c.Calls.HangUpAsync(call.Id, c.T.UserId);
        Assert.Equal(CallStatus.RepMissed, call.Status);
    }

    [Fact]
    public async Task Calling_needs_setup_a_rep_phone_and_an_allowed_number()
    {
        using (var off = new CallTestDb(provider: ""))
        {
            var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => off.CallAsync(off.Lead()));
            Assert.Contains("isn't set up", ex.Message);
        }

        using (var noPhone = new CallTestDb(agentNumber: null))
        {
            var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => noPhone.CallAsync(noPhone.Lead()));
            Assert.Contains("My calls", ex.Message);
        }

        using var c = new CallTestDb();
        var lead = c.Lead();
        await Assert.ThrowsAsync<BusinessRuleException>(() => c.CallAsync(lead, "+91 99999 00000")); // not the prospect's number
        lead.DoNotCall = true;
        await c.T.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() => c.CallAsync(lead));
        Assert.Empty(c.T.Db.PhoneCalls);
    }

    [Fact]
    public async Task One_call_at_a_time_and_no_logging_while_live()
    {
        using var c = new CallTestDb();
        var lead = c.Lead();
        var call = await c.CallAsync(lead);

        await Assert.ThrowsAsync<BusinessRuleException>(() => c.CallAsync(lead));
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => c.Calls.LogAsync(call.Id, c.T.UserId, StepOutcome.Connected, null));
        Assert.Contains("Hang up", ex.Message);

        await c.Calls.HangUpAsync(call.Id, c.T.UserId);
        Assert.Equal(CallStatus.CallingRep, (await c.CallAsync(lead)).Status);
    }

    [Fact]
    public async Task Provider_errors_fail_the_call_with_a_clear_message()
    {
        using var c = new CallTestDb();
        var lead = c.Lead("+91 98200 19999");

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => c.CallAsync(lead));
        Assert.Equal("That phone number isn't valid.", ex.Message);
        Assert.Equal(CallStatus.Failed, Assert.Single(c.T.Db.PhoneCalls).Status);
    }

    [Fact]
    public async Task The_sync_job_logs_forgotten_one_off_calls_but_not_step_calls()
    {
        using var c = new CallTestDb();
        var lead = c.Lead();
        var call = await c.CallAsync(lead);
        await c.AfterAsync(call, 40);
        await c.Calls.HangUpAsync(call.Id, c.T.UserId);

        await c.Calls.SyncOpenCallsAsync();
        Assert.Null(call.LoggedAtUtc); // too soon

        c.T.Clock.UtcNow = c.T.Clock.UtcNow.Add(CallService.AutoLogAfter).AddMinutes(1);
        await c.Calls.SyncOpenCallsAsync();
        Assert.NotNull(call.LoggedAtUtc);
        Assert.Equal(StepOutcome.Connected, call.Outcome);
        Assert.Single(c.T.Db.Activities, a => a.PhoneCallId == call.Id);
    }

    [Fact]
    public async Task Recorded_calls_can_be_played_back()
    {
        using var c = new CallTestDb(record: true);
        var call = await c.CallAsync(c.Lead());
        await c.AfterAsync(call, 20);
        call = await c.Calls.HangUpAsync(call.Id, c.T.UserId);

        Assert.True(call.Recorded);
        Assert.True(call.HasRecording);
        var recording = await c.Calls.OpenRecordingAsync(call);
        Assert.NotNull(recording);
        Assert.Equal("audio/wav", recording!.ContentType);
    }

    [Fact]
    public async Task Rep_phone_number_is_cleaned_up_and_validated()
    {
        using var c = new CallTestDb(agentNumber: null);
        Assert.Equal("+919900011122", await c.Calls.SetAgentNumberAsync(c.T.UserId, "099000 11122"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => c.Calls.SetAgentNumberAsync(c.T.UserId, "abc"));
        Assert.Null(await c.Calls.SetAgentNumberAsync(c.T.UserId, ""));
    }

    [Theory]
    [InlineData("queued", null, CallStatus.CallingRep)]
    [InlineData("ringing", null, CallStatus.CallingRep)]
    [InlineData("in-progress", null, CallStatus.Ringing)]
    [InlineData("no-answer", null, CallStatus.RepMissed)]
    [InlineData("completed", null, CallStatus.RepMissed)]
    [InlineData("in-progress", "ringing", CallStatus.Ringing)]
    [InlineData("in-progress", "in-progress", CallStatus.InProgress)]
    [InlineData("completed", "completed", CallStatus.Completed)]
    [InlineData("completed", "no-answer", CallStatus.NoAnswer)]
    [InlineData("completed", "busy", CallStatus.Busy)]
    [InlineData("completed", "canceled", CallStatus.RepMissed)]
    public void Twilio_legs_map_to_one_status(string parent, string? child, CallStatus expected) =>
        Assert.Equal(expected, TwilioTelephonyProvider.Map(parent, child));

    [Fact]
    public void Twilio_errors_are_explained()
    {
        Assert.Contains("verified numbers", TwilioTelephonyProvider.Explain(HttpStatusCode.BadRequest, 21219));
        Assert.Contains("Geo permissions", TwilioTelephonyProvider.Explain(HttpStatusCode.BadRequest, 21215));
        Assert.Contains("auth token", TwilioTelephonyProvider.Explain(HttpStatusCode.Unauthorized, null));
    }

    [Fact]
    public async Task Dialer_pad_links_a_typed_number_to_its_lead()
    {
        using var c = new CallTestDb();
        var lead = c.Lead("+91 98200 77889");

        var call = await c.DialAsync("098200-77889");
        Assert.Equal(lead.Id, call.LeadId);
        Assert.Null(call.ContactId);

        await c.TalkAndHangUpAsync(call);
        await c.Calls.LogAsync(call.Id, c.T.UserId, StepOutcome.Connected, "Called from the pad");
        Assert.Contains(c.T.Db.Activities, a => a.LeadId == lead.Id && a.PhoneCallId == call.Id && a.Body == "Called from the pad");
    }

    [Fact]
    public async Task Dialer_pad_finds_contacts_too()
    {
        using var c = new CallTestDb();
        var contact = new Contact { FirstName = "Anil", LastName = "Rao", MobilePhone = "9845011223", OwnerId = c.T.UserId };
        c.T.Db.Contacts.Add(contact);
        await c.T.Db.SaveChangesAsync();

        var matches = await c.Calls.FindByNumberAsync("+919845011223");
        Assert.Equal(contact.Id, Assert.Single(matches).Id);
        Assert.Equal(contact.Id, (await c.DialAsync("+91 98450 11223")).ContactId);
    }

    [Fact]
    public async Task Unknown_numbers_are_saved_under_my_calls_only()
    {
        using var c = new CallTestDb();
        var call = await c.DialAsync("+91 80 4000 1234");
        Assert.Null(call.LeadId);
        Assert.Null(call.ContactId);

        await c.TalkAndHangUpAsync(call);
        await c.Calls.LogAsync(call.Id, c.T.UserId, StepOutcome.WrongNumber, "Reception");

        Assert.NotNull(call.LoggedAtUtc);
        Assert.Equal("Reception", call.Notes);
        Assert.Null(call.ActivityId);
        Assert.Empty(c.T.Db.Activities);

        // The auto-log job skips them without failing.
        var other = await c.DialAsync("+91 80 4000 5678");
        await c.TalkAndHangUpAsync(other);
        c.T.Clock.UtcNow = c.T.Clock.UtcNow.Add(CallService.AutoLogAfter).AddMinutes(1);
        await c.Calls.SyncOpenCallsAsync();
        Assert.NotNull(other.LoggedAtUtc);
        Assert.Empty(c.T.Db.Activities);
    }

    [Fact]
    public async Task Dialer_pad_blocks_do_not_call_numbers_and_rejects_junk()
    {
        using var c = new CallTestDb();
        var lead = c.Lead("+91 98200 77889");
        lead.DoNotCall = true;
        await c.T.Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => c.DialAsync("9820077889"));
        Assert.Contains("Do not call", ex.Message);
        await Assert.ThrowsAsync<BusinessRuleException>(() => c.DialAsync("12"));
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            c.Calls.StartAsync(new CallStartRequest(c.T.UserId, null, null, "+91 80 4000 1234", Guid.NewGuid())));
        Assert.Empty(c.T.Db.PhoneCalls);
    }

    [Fact]
    public async Task Admins_can_limit_which_countries_are_called()
    {
        using var c = new CallTestDb(countries: ["91"]);

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => c.DialAsync("+1 415 555 0100"));
        Assert.Contains("country", ex.Message);
        Assert.False(c.Calls.CountryAllowed("+14155550100"));
        Assert.True(c.Calls.CountryAllowed("+919820077889"));
        Assert.Equal(CallStatus.CallingRep, (await c.DialAsync("+91 80 4000 1234")).Status);
    }

    [Fact]
    public void Durations_read_like_a_clock() =>
        Assert.Equal(["0:07", "3:12", "1:02:03"], new[] { 7, 192, 3723 }.Select(CallService.FormatDuration));
}
