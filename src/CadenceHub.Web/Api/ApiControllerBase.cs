using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CadenceHub.Web.Api;

/// <summary>Shared setup for /api/v1: API key sign-in, read access by default, rate limits, no cookies or anti-forgery.</summary>
[ApiController]
[Authorize(Policy = ApiPolicies.Read)]
[IgnoreAntiforgeryToken]
[EnableRateLimiting(ApiPolicies.RateLimit)]
[Produces("application/json")]
public abstract class ApiControllerBase : ControllerBase
{
    protected Guid ActingUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    protected static int Size(int pageSize) => Math.Clamp(pageSize, 1, 200);

    protected static int Page(int page) => Math.Max(1, page);

    protected ObjectResult Problem(int status, string title) =>
        StatusCode(status, new ProblemDetails { Status = status, Title = title });

    protected static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
