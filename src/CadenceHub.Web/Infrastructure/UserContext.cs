using System.Security.Claims;
using CadenceHub.Infrastructure.Identity;

namespace CadenceHub.Web.Infrastructure;

/// <summary>Helpers for the signed-in user: id, name and local time.</summary>
public static class UserContext
{
    public static Guid Id(this ClaimsPrincipal user) =>
        Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? throw new InvalidOperationException("No signed-in user."));

    public static string FirstName(this ClaimsPrincipal user) =>
        user.FindFirstValue(AppClaimsPrincipalFactory.FirstNameClaim) ?? "";

    public static TimeZoneInfo TimeZone(this ClaimsPrincipal user)
    {
        var id = user.FindFirstValue(AppClaimsPrincipalFactory.TimeZoneClaim) ?? "Asia/Kolkata";
        return TimeZoneInfo.TryFindSystemTimeZoneById(id, out var tz) ? tz : TimeZoneInfo.Utc;
    }

    public static DateTime ToLocal(this ClaimsPrincipal user, DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), user.TimeZone());

    /// <summary>UTC instant at the end of the user's current local day (work queue "due today").</summary>
    public static DateTime EndOfTodayUtc(this ClaimsPrincipal user, DateTime nowUtc)
    {
        var tz = user.TimeZone();
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz);
        var localEnd = localNow.Date.AddDays(1);
        return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localEnd, DateTimeKind.Unspecified), tz);
    }

    /// <summary>Converts a date and time the user typed (their local time) to UTC.</summary>
    public static DateTime LocalToUtc(this ClaimsPrincipal user, DateTime local) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), user.TimeZone());
}
