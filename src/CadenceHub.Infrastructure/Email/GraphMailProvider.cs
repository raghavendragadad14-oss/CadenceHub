using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CadenceHub.Core.Entities;
using Microsoft.Extensions.Logging;

namespace CadenceHub.Infrastructure.Email;

/// <summary>Outlook / Microsoft 365 mail and calendar through Microsoft Graph, acting as the signed-in rep.</summary>
public class GraphMailProvider(IHttpClientFactory http, MicrosoftIdentityClient identity, ILogger<GraphMailProvider> logger) : IMailProvider
{
    public const string HttpClientName = "microsoft-graph";
    private const int MaxPages = 10;

    public MailProviderKind Kind => MailProviderKind.Microsoft365;

    public async Task<SentMail> SendAsync(MailboxConnection mailbox, OutgoingMail mail, CancellationToken ct = default)
    {
        // Create a draft first so we learn the conversation id (used to match replies), then send it.
        var draft = await SendJsonAsync(mailbox, HttpMethod.Post, "me/messages", new JsonObject
        {
            ["subject"] = mail.Subject,
            ["body"] = new JsonObject { ["contentType"] = "HTML", ["content"] = mail.BodyHtml },
            ["toRecipients"] = new JsonArray(Recipient(mail.ToAddress, mail.ToName)),
        }, ct);

        var id = draft?["id"]?.GetValue<string>() ?? throw new MailProviderException("Outlook didn't create the email.");
        await SendJsonAsync(mailbox, HttpMethod.Post, $"me/messages/{Uri.EscapeDataString(id)}/send", null, ct);

        return new SentMail(id, draft?["conversationId"]?.GetValue<string>(), draft?["internetMessageId"]?.GetValue<string>());
    }

    public async Task<IReadOnlyList<ReceivedMail>> GetReceivedAsync(MailboxConnection mailbox, DateTime sinceUtc, CancellationToken ct = default)
    {
        var results = new List<ReceivedMail>();
        string? url = "me/mailFolders/inbox/messages"
                      + $"?$filter=receivedDateTime ge {sinceUtc:yyyy-MM-ddTHH:mm:ssZ}"
                      + "&$orderby=receivedDateTime asc"
                      + "&$select=id,conversationId,internetMessageId,from,subject,bodyPreview,receivedDateTime"
                      + "&$top=50";

        for (var page = 0; url is not null && page < MaxPages; page++)
        {
            var json = await SendJsonAsync(mailbox, HttpMethod.Get, url, null, ct);
            foreach (var m in json?["value"]?.AsArray() ?? [])
            {
                if (m is null) continue;
                var from = m["from"]?["emailAddress"];
                results.Add(new ReceivedMail(
                    m["id"]!.GetValue<string>(),
                    m["conversationId"]?.GetValue<string>(),
                    m["internetMessageId"]?.GetValue<string>(),
                    from?["address"]?.GetValue<string>() ?? "",
                    from?["name"]?.GetValue<string>(),
                    m["subject"]?.GetValue<string>() ?? "",
                    m["bodyPreview"]?.GetValue<string>(),
                    m["receivedDateTime"]?.GetValue<DateTime>().ToUniversalTime() ?? sinceUtc));
            }

            url = json?["@odata.nextLink"]?.GetValue<string>();
        }

        return results;
    }

    public async Task CreateEventAsync(MailboxConnection mailbox, OutgoingEvent ev, CancellationToken ct = default) =>
        await SendJsonAsync(mailbox, HttpMethod.Post, "me/events", new JsonObject
        {
            ["subject"] = ev.Subject,
            ["body"] = new JsonObject { ["contentType"] = "Text", ["content"] = ev.Body ?? "" },
            ["start"] = new JsonObject { ["dateTime"] = ev.StartUtc.ToString("yyyy-MM-ddTHH:mm:ss"), ["timeZone"] = "UTC" },
            ["end"] = new JsonObject { ["dateTime"] = ev.EndUtc.ToString("yyyy-MM-ddTHH:mm:ss"), ["timeZone"] = "UTC" },
            ["attendees"] = new JsonArray(new JsonObject
            {
                ["emailAddress"] = new JsonObject { ["address"] = ev.AttendeeAddress, ["name"] = ev.AttendeeName ?? ev.AttendeeAddress },
                ["type"] = "required",
            }),
        }, ct);

    private static JsonObject Recipient(string address, string? name) =>
        new() { ["emailAddress"] = new JsonObject { ["address"] = address, ["name"] = name ?? address } };

    private async Task<JsonObject?> SendJsonAsync(MailboxConnection mailbox, HttpMethod method, string url, JsonObject? body, CancellationToken ct)
    {
        var token = await identity.GetAccessTokenAsync(mailbox, ct);
        var client = http.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new MailProviderException("Couldn't reach Outlook. Check the internet connection and try again.", inner: ex);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                return response.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.NoContent || response.Content.Headers.ContentLength == 0
                    ? null
                    : await response.Content.ReadFromJsonAsync<JsonObject>(ct);
            }

            var error = (await response.Content.ReadFromJsonAsync<JsonObject>(ct))?["error"]?["code"]?.GetValue<string>();
            logger.LogWarning("Graph {Method} {Path} failed: {Status} {Code}", method, url.Split('?')[0], (int)response.StatusCode, error);
            throw response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => new MailProviderException("Your Outlook sign-in has expired. Connect Outlook again.", needsReconnect: true),
                HttpStatusCode.Forbidden => new MailProviderException("Outlook refused this. Your account may not have a mailbox, or an admin must approve the app.", needsReconnect: true),
                HttpStatusCode.TooManyRequests => new MailProviderException("Outlook is limiting how fast we send. Try again in a minute."),
                _ => new MailProviderException($"Outlook returned an error ({(int)response.StatusCode}). Try again."),
            };
        }
    }
}
