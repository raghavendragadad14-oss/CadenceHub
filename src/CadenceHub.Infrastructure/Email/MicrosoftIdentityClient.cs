using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CadenceHub.Core.Entities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CadenceHub.Infrastructure.Email;

public record MicrosoftProfile(string Email, string? DisplayName);

/// <summary>
/// OAuth 2.0 authorization-code flow against Microsoft Entra ID, and access tokens for Graph.
/// Refresh tokens are stored encrypted; access tokens are only kept in memory until they expire.
/// </summary>
public class MicrosoftIdentityClient(
    IHttpClientFactory http,
    IOptions<MicrosoftOptions> options,
    IDataProtectionProvider protection,
    IMemoryCache cache,
    ILogger<MicrosoftIdentityClient> logger)
{
    public const string HttpClientName = "microsoft-identity";
    private readonly IDataProtector _tokens = protection.CreateProtector("CadenceHub.MailboxTokens.v1");
    private MicrosoftOptions Options => options.Value;

    public bool IsConfigured => Options.IsConfigured;

    public string BuildAuthorizeUrl(string redirectUri, string state)
    {
        var q = new Dictionary<string, string>
        {
            ["client_id"] = Options.ClientId!,
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            ["response_mode"] = "query",
            ["scope"] = MicrosoftOptions.Scopes,
            ["state"] = state,
            ["prompt"] = "select_account",
        };
        return $"https://login.microsoftonline.com/{Uri.EscapeDataString(Options.TenantId)}/oauth2/v2.0/authorize?"
               + string.Join("&", q.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    /// <summary>Swaps the code from the sign-in redirect for tokens and fills in the mailbox.</summary>
    public async Task<MicrosoftProfile> RedeemCodeAsync(MailboxConnection mailbox, string code, string redirectUri, CancellationToken ct = default)
    {
        var json = await TokenRequestAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
        }, ct);

        var accessToken = Store(mailbox, json);
        var client = http.CreateClient(GraphMailProvider.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, "me?$select=mail,userPrincipalName,displayName");
        request.Headers.Authorization = new("Bearer", accessToken);
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new MailProviderException("Signed in, but couldn't read your Microsoft profile. Try connecting again.");
        }

        var me = await response.Content.ReadFromJsonAsync<JsonObject>(ct);
        var email = me?["mail"]?.GetValue<string>() ?? me?["userPrincipalName"]?.GetValue<string>()
            ?? throw new MailProviderException("Your Microsoft account has no mailbox address.");
        return new MicrosoftProfile(email, me?["displayName"]?.GetValue<string>());
    }

    /// <summary>A valid access token for the mailbox, refreshing it when needed. May rotate the stored refresh token; the caller saves.</summary>
    public async Task<string> GetAccessTokenAsync(MailboxConnection mailbox, CancellationToken ct = default)
    {
        var key = "graph-token:" + mailbox.Id;
        if (cache.TryGetValue<string>(key, out var cached) && cached is not null)
        {
            return cached;
        }

        if (mailbox.ProtectedRefreshToken is null)
        {
            throw new MailProviderException("Your mailbox isn't connected. Connect Outlook again.", needsReconnect: true);
        }

        string refreshToken;
        try
        {
            refreshToken = _tokens.Unprotect(mailbox.ProtectedRefreshToken);
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            throw new MailProviderException("Your Outlook connection can't be read any more. Connect Outlook again.", needsReconnect: true, ex);
        }

        var json = await TokenRequestAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
        }, ct);
        return Store(mailbox, json);
    }

    public void Forget(MailboxConnection mailbox)
    {
        cache.Remove("graph-token:" + mailbox.Id);
        mailbox.ProtectedRefreshToken = null;
    }

    private string Store(MailboxConnection mailbox, JsonObject json)
    {
        var access = json["access_token"]?.GetValue<string>()
            ?? throw new MailProviderException("Microsoft didn't return an access token.");
        if (json["refresh_token"]?.GetValue<string>() is { Length: > 0 } refresh)
        {
            mailbox.ProtectedRefreshToken = _tokens.Protect(refresh);
        }

        var seconds = json["expires_in"]?.GetValue<int>() ?? 3600;
        cache.Set("graph-token:" + mailbox.Id, access, TimeSpan.FromSeconds(Math.Max(60, seconds - 120)));
        return access;
    }

    private async Task<JsonObject> TokenRequestAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        if (!IsConfigured)
        {
            throw new MailProviderException("Outlook isn't set up for this app yet. Ask an admin to add the Microsoft app registration.");
        }

        form["client_id"] = Options.ClientId!;
        form["client_secret"] = Options.ClientSecret!;
        form["scope"] = MicrosoftOptions.Scopes;

        var client = http.CreateClient(HttpClientName);
        using var response = await client.PostAsync(
            $"https://login.microsoftonline.com/{Uri.EscapeDataString(Options.TenantId)}/oauth2/v2.0/token",
            new FormUrlEncodedContent(form), ct);
        var json = await response.Content.ReadFromJsonAsync<JsonObject>(ct) ?? [];
        if (response.IsSuccessStatusCode)
        {
            return json;
        }

        var error = json["error"]?.GetValue<string>();
        // Log the error code only: the description can echo request details.
        logger.LogWarning("Microsoft token request failed: {Status} {Error}", (int)response.StatusCode, error);
        var reconnect = error is "invalid_grant" or "interaction_required" or "consent_required";
        throw new MailProviderException(
            reconnect ? "Your Outlook sign-in has expired. Connect Outlook again." : "Microsoft sign-in failed. Try again in a minute.",
            reconnect);
    }
}
