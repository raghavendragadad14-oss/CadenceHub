using Microsoft.AspNetCore.Identity;

namespace CadenceHub.Infrastructure.Identity;

/// <summary>A person who signs in to CadenceHub (admin, cadence creator or rep).</summary>
public class AppUser : IdentityUser<Guid>
{
    public string FirstName { get; set; } = string.Empty;

    public string LastName { get; set; } = string.Empty;

    /// <summary>Inactive users cannot sign in but keep their records and history.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>IANA time zone id, e.g. "Asia/Kolkata". Used for calling hours and send times.</summary>
    public string TimeZoneId { get; set; } = "Asia/Kolkata";

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>Set when an admin creates the user or resets their password: they must pick their own at next sign-in.</summary>
    public bool MustChangePassword { get; set; }

    public DateTime? LastSignInAtUtc { get; set; }

    public string FullName => $"{FirstName} {LastName}".Trim();

    public string Initials =>
        string.Concat(new[] { FirstName, LastName }
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => char.ToUpperInvariant(n[0])));
}
