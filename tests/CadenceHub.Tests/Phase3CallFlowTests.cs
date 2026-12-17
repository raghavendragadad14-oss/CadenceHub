using System.Net;
using System.Text.Json;
using CadenceHub.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Tests;

/// <summary>Calling through the real pages, with the test provider.</summary>
public partial class Phase1FlowTests
{
    [Fact]
    public async Task Call_a_lead_from_the_dialer_and_log_a_call_step()
    {
        var client = await SignedInClientAsync();
        await PostAsync(client, "/Calls", "/Calls/SetNumber", new() { ["number"] = "099000 11122" });
        Assert.Contains("919900011122", await client.GetStringAsync("/Calls"));

        var cadenceId = IdFrom(await PostAsync(client, "/Cadences/Create", "/Cadences/Create", new() { ["Name"] = "Call cadence" }));
        await PostAsync(client, $"/Cadences/Details/{cadenceId}", $"/Cadences/AddStep/{cadenceId}", new()
        {
            ["Type"] = "Call", ["DelayDays"] = "0", ["Priority"] = "Normal", ["Instructions"] = "Intro call",
        });
        await PostAsync(client, $"/Cadences/Details/{cadenceId}", $"/Cadences/Activate/{cadenceId}", new());
        var leadId = IdFrom(await PostAsync(client, "/Leads/Create", "/Leads/Create", new()
        {
            ["FirstName"] = "Kiran", ["LastName"] = "Calltest", ["Company"] = "Fox Ltd", ["Phone"] = "+91 98200 55501",
            ["Status"] = "New", ["OwnerId"] = await AdminIdAsync(),
        }));

        // One-off call from the dialer: start, poll, hang up before anyone answers.
        var dialer = await client.GetStringAsync($"/Calls/New?leadId={leadId}");
        Assert.Contains("data-callbar", dialer);
        var started = await PostJsonAsync(client, $"/Calls/New?leadId={leadId}", "/Calls/Start", new()
        {
            ["leadId"] = leadId.ToString(), ["number"] = "+91 98200 55501",
        });
        Assert.Equal("CallingRep", started.GetProperty("status").GetString());
        var callId = started.GetProperty("id").GetGuid();
        Assert.Equal("CallingRep", JsonDocument.Parse(await client.GetStringAsync($"/Calls/Status/{callId}")).RootElement.GetProperty("status").GetString());
        var ended = await PostJsonAsync(client, $"/Calls/New?leadId={leadId}", $"/Calls/HangUp/{callId}", new());
        Assert.True(ended.GetProperty("final").GetBoolean());

        // The dialer's log form carries its own anti-forgery token and saves the call.
        var logForm = dialer[dialer.IndexOf("data-call-logform", StringComparison.Ordinal)..];
        logForm = logForm[..logForm.IndexOf("</form>", StringComparison.Ordinal)];
        var logToken = TokenRegex().Match(logForm).Groups[1].Value;
        Assert.NotEmpty(logToken);
        var logged = await client.PostAsync("/Calls/Log", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = logToken, ["callId"] = callId.ToString(), ["outcome"] = "NoAnswer",
            ["notes"] = "Rang out", ["returnUrl"] = $"/Leads/Details/{leadId}",
        }));
        Assert.Equal(HttpStatusCode.Redirect, logged.StatusCode);
        Assert.Contains("Rang out", await client.GetStringAsync($"/Leads/Details/{leadId}"));

        // Someone else's number is refused.
        var page = await client.GetAsync($"/Calls/New?leadId={leadId}");
        var refused = await client.PostAsync("/Calls/Start", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(await page.Content.ReadAsStringAsync()), ["leadId"] = leadId.ToString(), ["number"] = "+91 90000 00001",
        }));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        // Call step: the step page has the call bar; a finished call logged there completes the step.
        await PostAsync(client, $"/Leads/Details/{leadId}", "/Cadences/Enroll", new() { ["CadenceId"] = cadenceId.ToString(), ["LeadIds"] = leadId.ToString() });
        var taskId = await WithDbAsync(db => db.StepTasks.Where(t => t.Enrollment!.LeadId == leadId).Select(t => t.Id).SingleAsync());
        Assert.Contains("data-callbar", await client.GetStringAsync($"/work-queue/Step/{taskId}"));
        var stepCall = await PostJsonAsync(client, $"/work-queue/Step/{taskId}", "/Calls/Start", new()
        {
            ["leadId"] = leadId.ToString(), ["stepTaskId"] = taskId.ToString(), ["number"] = "+91 98200 55501",
        });
        var stepCallId = stepCall.GetProperty("id").GetGuid();
        await WithDbAsync(async db =>
        {
            var c = await db.PhoneCalls.SingleAsync(x => x.Id == stepCallId);
            c.Status = CallStatus.Completed;
            c.DurationSeconds = 95;
            c.EndedAtUtc = DateTime.UtcNow;
            return await db.SaveChangesAsync();
        });
        await PostAsync(client, $"/work-queue/Step/{taskId}", $"/work-queue/Complete/{taskId}", new()
        {
            ["outcome"] = "Connected", ["notes"] = "Booked a demo", ["callId"] = stepCallId.ToString(),
        });

        Assert.Equal(StepTaskStatus.Completed, await WithDbAsync(db => db.StepTasks.Where(t => t.Id == taskId).Select(t => t.Status).SingleAsync()));
        var record = await client.GetStringAsync($"/Leads/Details/{leadId}");
        Assert.Contains("Booked a demo", record);
        Assert.Contains("1:35", record);
        Assert.Contains("Kiran Calltest", await client.GetStringAsync("/Calls"));
    }

    [Fact]
    public async Task Dialer_pad_looks_up_and_calls_a_typed_number()
    {
        var client = await SignedInClientAsync();
        await PostAsync(client, "/Calls", "/Calls/SetNumber", new() { ["number"] = "+91 99000 11122" });
        var leadId = IdFrom(await PostAsync(client, "/Leads/Create", "/Leads/Create", new()
        {
            ["FirstName"] = "Pad", ["LastName"] = "Dialtest", ["Company"] = "Gamma Co", ["MobilePhone"] = "+91 97400 12121",
            ["Status"] = "New", ["OwnerId"] = await AdminIdAsync(),
        }));

        var home = await client.GetStringAsync("/");
        Assert.Contains("aria-label=\"Dialer pad\"", home);
        Assert.Contains("data-dialpad", home);

        var found = JsonDocument.Parse(await client.GetStringAsync("/Calls/Lookup?number=097400%2012121")).RootElement;
        Assert.True(found.GetProperty("allowed").GetBoolean());
        Assert.Equal("Pad Dialtest", found.GetProperty("matches")[0].GetProperty("name").GetString());
        Assert.False(JsonDocument.Parse(await client.GetStringAsync("/Calls/Lookup?number=12")).RootElement.GetProperty("valid").GetBoolean());

        var started = await PostJsonAsync(client, "/", "/Calls/Start", new() { ["number"] = "097400 12121" });
        var callId = started.GetProperty("id").GetGuid();
        Assert.Equal(Guid.Parse(leadId.ToString()), await WithDbAsync(db => db.PhoneCalls.Where(c => c.Id == callId).Select(c => c.LeadId!.Value).SingleAsync()));
        await PostJsonAsync(client, "/", $"/Calls/HangUp/{callId}", new());
    }

    private static async Task<JsonElement> PostJsonAsync(HttpClient client, string pageUrl, string postUrl, Dictionary<string, string> fields)
    {
        var page = await client.GetAsync(pageUrl);
        fields["__RequestVerificationToken"] = Token(await page.Content.ReadAsStringAsync());
        var response = await client.PostAsync(postUrl, new FormUrlEncodedContent(fields));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"POST {postUrl} returned {(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }
}
