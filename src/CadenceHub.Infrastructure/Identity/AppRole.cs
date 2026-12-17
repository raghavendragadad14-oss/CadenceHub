using Microsoft.AspNetCore.Identity;

namespace CadenceHub.Infrastructure.Identity;

public class AppRole : IdentityRole<Guid>
{
    public AppRole() { }

    public AppRole(string roleName) : base(roleName) { }
}
