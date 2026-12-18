using System.Security.Claims;
using System.Text.Encodings.Web;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Api;
using CadenceHub.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace CadenceHub.Web.Api;

/// <summary>
/// Signs API requests in with an API key from "Authorization: Bearer chk_..." or "X-Api-Key: chk_...".
/// The request then acts as the key's chosen user, so created records get that owner.
/// </summary>
public class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    ApiKeyService keys,
    UserManager<AppUser> users)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";
    public const string KeyIdClaim = "cadencehub:api_key";
    public const string AccessClaim = "cadencehub:api_access";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var secret = Request.Headers["X-Api-Key"].FirstOrDefault();
        var auth = Request.Headers.Authorization.FirstOrDefault();
        if (secret is null && auth is not null && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            secret = auth["Bearer ".Length..].Trim();
        }

        if (string.IsNullOrEmpty(secret)) return AuthenticateResult.NoResult();

        var key = await keys.FindUsableAsync(secret, Context.RequestAborted);
        if (key is null) return AuthenticateResult.Fail("Unknown, revoked or expired API key.");

        var user = await users.FindByIdAsync(key.ActsAsUserId.ToString());
        if (user is null || !user.IsActive) return AuthenticateResult.Fail("The key's user is no longer active.");

        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, $"API key: {key.Name}"),
            new Claim(KeyIdClaim, key.Id.ToString()),
            new Claim(AccessClaim, key.Access.ToString()),
            new Claim(AppClaimsPrincipalFactory.TimeZoneClaim, user.TimeZoneId),
        ], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = 401;
        Response.Headers.WWWAuthenticate = "Bearer";
        await Response.WriteAsJsonAsync(new { title = "Send a valid API key in the Authorization header: Bearer chk_...", status = 401 });
    }

    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = 403;
        await Response.WriteAsJsonAsync(new { title = "This API key can only read. Ask an admin for a read and write key.", status = 403 });
    }
}

public static class ApiPolicies
{
    public const string Read = "ApiRead";
    public const string Write = "ApiWrite";
    public const string RateLimit = "api";

    public static bool CanWrite(ClaimsPrincipal user) =>
        user.HasClaim(ApiKeyAuthenticationHandler.AccessClaim, nameof(ApiKeyAccess.ReadWrite));
}
