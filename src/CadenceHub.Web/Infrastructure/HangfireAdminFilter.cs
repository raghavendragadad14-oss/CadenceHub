using CadenceHub.Core.Security;
using Hangfire.Dashboard;

namespace CadenceHub.Web.Infrastructure;

/// <summary>Only signed-in admins can open the background jobs dashboard at /jobs.</summary>
public sealed class HangfireAdminFilter : IDashboardAuthorizationFilter
{
    public bool Authorize(DashboardContext context)
    {
        var user = context.GetHttpContext().User;
        return user.Identity?.IsAuthenticated == true && user.IsInRole(Roles.Admin);
    }
}
