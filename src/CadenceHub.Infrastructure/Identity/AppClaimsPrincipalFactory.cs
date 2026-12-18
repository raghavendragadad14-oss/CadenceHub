using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace CadenceHub.Infrastructure.Identity;

/// <summary>Adds the user's display name and initials to the sign-in cookie.</summary>
public class AppClaimsPrincipalFactory(
    UserManager<AppUser> userManager,
    RoleManager<AppRole> roleManager,
    IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<AppUser, AppRole>(userManager, roleManager, options)
{
    public const string FullNameClaim = "cadencehub:full_name";
    public const string InitialsClaim = "cadencehub:initials";
    public const string TimeZoneClaim = "cadencehub:tz";
    public const string FirstNameClaim = "cadencehub:first_name";
    public const string MustChangePasswordClaim = "cadencehub:must_change_password";

    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(FullNameClaim, user.FullName.Length > 0 ? user.FullName : user.Email ?? ""));
        identity.AddClaim(new Claim(InitialsClaim, user.Initials.Length > 0 ? user.Initials : "?"));
        identity.AddClaim(new Claim(TimeZoneClaim, user.TimeZoneId));
        identity.AddClaim(new Claim(FirstNameClaim, user.FirstName));
        if (user.MustChangePassword) identity.AddClaim(new Claim(MustChangePasswordClaim, "1"));
        return identity;
    }
}
