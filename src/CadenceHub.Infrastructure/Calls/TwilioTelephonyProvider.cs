using System.Net;
using System.Net.Http.Headers;
using System.Security;
using System.Text;
using System.Text.Json;
using CadenceHub.Core.Entities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CadenceHub.Infrastructure.Calls;

/// <summary>
/// Click-to-call through the Twilio REST API. Twilio rings the rep's phone; when they answer,
/// inline TwiML dials the prospect. Status is read by polling, so no public webhook URL is needed.
/// </summary>
public class TwilioTelephonyProvider(
    IHttpClientFactory httpFactory, IOptions<TwilioOptions> options, ILogger<TwilioTelephonyProvider> log) : ITelephonyProvider
{
    public const string HttpClientName = "twilio";

    private TwilioOptions O => options.Value;

    public TelephonyProviderKind Kind => TelephonyProviderKind.Twilio;

    public async Task<string> StartBridgeCallAsync(BridgeCallRequest request, CancellationToken ct = default)
    {
        var from = SecurityElement.Escape(O.FromNumber);
        var to = SecurityElement.Escape(request.ProspectNumber);
        var record = request.Record ? " record=\"record-from-answer-dual\"" : "";
        var twiml = $"<Response><Say>Connecting your call.</Say><Dial callerId=\"{from}\" timeout=\"30\"{record}><Number>{to}</Number></Dial></Response>";

        using var doc = await SendAsync(HttpMethod.Post, "Calls.json", new Dictionary<string, string>
        {
            ["To"] = request.AgentNumber,
            ["From"] = O.FromNumber,
            ["Twiml"] = twiml,
            ["Timeout"] = "25",
        }, ct);
        return doc.RootElement.GetProperty("sid").GetString()!;
    }

    public async Task<ProviderCallStatus> GetStatusAsync(string providerCallId, CancellationToken ct = default)
    {
        using var parent = await SendAsync(HttpMethod.Get, $"Calls/{Uri.EscapeDataString(providerCallId)}.json", null, ct);
        using var children = await SendAsync(HttpMethod.Get, $"Calls.json?ParentCallSid={Uri.EscapeDataString(providerCallId)}&PageSize=5", null, ct);

        var parentStatus = parent.RootElement.GetProperty("status").GetString();
        var child = children.RootElement.GetProperty("calls").EnumerateArray().Select(c => (JsonElement?)c).FirstOrDefault();
        var childStatus = child?.GetProperty("status").GetString();
        var duration = child is { } c2 && int.TryParse(c2.GetProperty("duration").GetString(), out var d) ? d : 0;

        var status = Map(parentStatus, childStatus);
        var hasRecording = false;
        if (status == CallStatus.Completed)
        {
            using var recs = await SendAsync(HttpMethod.Get, $"Calls/{Uri.EscapeDataString(providerCallId)}/Recordings.json", null, ct);
            hasRecording = recs.RootElement.GetProperty("recordings").GetArrayLength() > 0;
        }

        return new ProviderCallStatus(status, duration, hasRecording);
    }

    /// <summary>Turns the rep leg (parent) and prospect leg (child) into one status.</summary>
    public static CallStatus Map(string? parent, string? child)
    {
        if (child is not null)
        {
            return child switch
            {
                "queued" or "initiated" or "ringing" => CallStatus.Ringing,
                "in-progress" => CallStatus.InProgress,
                "completed" => CallStatus.Completed,
                "no-answer" => CallStatus.NoAnswer,
                "busy" => CallStatus.Busy,
                "canceled" => CallStatus.RepMissed,
                _ => CallStatus.Failed,
            };
        }

        return parent switch
        {
            "queued" or "initiated" or "ringing" => CallStatus.CallingRep,
            "in-progress" => CallStatus.Ringing,
            "failed" => CallStatus.Failed,
            _ => CallStatus.RepMissed,
        };
    }

    public async Task HangUpAsync(string providerCallId, bool answered, CancellationToken ct = default)
    {
        // Twilio: "completed" ends a live call, "canceled" stops one that is still queued or ringing.
        try
        {
            using var _ = await SendAsync(HttpMethod.Post, $"Calls/{Uri.EscapeDataString(providerCallId)}.json",
                new Dictionary<string, string> { ["Status"] = "completed" }, ct);
        }
        catch (TelephonyException) when (!answered)
        {
            using var _ = await SendAsync(HttpMethod.Post, $"Calls/{Uri.EscapeDataString(providerCallId)}.json",
                new Dictionary<string, string> { ["Status"] = "canceled" }, ct);
        }
    }

    public async Task<RecordingStream?> OpenRecordingAsync(string providerCallId, CancellationToken ct = default)
    {
        using var recs = await SendAsync(HttpMethod.Get, $"Calls/{Uri.EscapeDataString(providerCallId)}/Recordings.json", null, ct);
        var first = recs.RootElement.GetProperty("recordings").EnumerateArray().FirstOrDefault();
        if (first.ValueKind != JsonValueKind.Object) return null;

        var sid = first.GetProperty("sid").GetString()!;
        var http = CreateClient();
        var response = await http.GetAsync($"Recordings/{Uri.EscapeDataString(sid)}.mp3", HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            response.Dispose();
            return null;
        }

        return new RecordingStream(await response.Content.ReadAsStreamAsync(ct), "audio/mpeg");
    }

    private HttpClient CreateClient()
    {
        var http = httpFactory.CreateClient(HttpClientName);
        http.BaseAddress = new Uri($"https://api.twilio.com/2010-04-01/Accounts/{Uri.EscapeDataString(O.AccountSid)}/");
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.ASCII.GetBytes($"{O.AccountSid}:{O.AuthToken}")));
        return http;
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, Dictionary<string, string>? form, CancellationToken ct)
    {
        if (!O.IsConfigured) throw new TelephonyException("Calling isn't set up on this server yet.");

        var http = CreateClient();
        using var request = new HttpRequestMessage(method, path);
        if (form is not null) request.Content = new FormUrlEncodedContent(form);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            log.LogWarning(ex, "Twilio request failed");
            throw new TelephonyException("Couldn't reach Twilio. Try again in a moment.");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode) return JsonDocument.Parse(body);

            int? code = null;
            try
            {
                using var err = JsonDocument.Parse(body);
                if (err.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number) code = c.GetInt32();
            }
            catch (JsonException)
            {
            }

            log.LogWarning("Twilio returned {Status} with error code {Code}", (int)response.StatusCode, code);
            throw new TelephonyException(Explain(response.StatusCode, code));
        }
    }

    /// <summary>Plain-language messages for the errors reps and admins actually hit.</summary>
    public static string Explain(HttpStatusCode status, int? code) => code switch
    {
        21211 or 13223 => "That phone number isn't valid.",
        21214 or 21217 => "That phone number can't be reached.",
        21215 or 13227 => "Twilio isn't allowed to call this country yet. An admin can turn it on under Voice → Geo permissions.",
        21219 or 21210 => "This Twilio trial account can only call verified numbers. Verify the number in Twilio, or upgrade the account.",
        21212 => "The Twilio 'from' number isn't valid. Check the calling settings.",
        20003 => "Twilio rejected the account ID or auth token. Check the calling settings.",
        _ when status == HttpStatusCode.Unauthorized => "Twilio rejected the account ID or auth token. Check the calling settings.",
        _ when status == HttpStatusCode.TooManyRequests => "Twilio is busy. Try again in a moment.",
        _ => $"Twilio couldn't place the call (error {code?.ToString() ?? ((int)status).ToString()}).",
    };
}
