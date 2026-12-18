using CadenceHub.Infrastructure.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CadenceHub.Web.Infrastructure;

/// <summary>Sends users who must pick a new password to their profile page until they do.</summary>
public class PasswordChangeFilter : IActionFilter
{
    public void OnActionExecuting(ActionExecutingContext context)
    {
        var user = context.HttpContext.User;
        if (user.Identity?.IsAuthenticated != true || !user.HasClaim(c => c.Type == AppClaimsPrincipalFactory.MustChangePasswordClaim))
        {
            return;
        }

        var controller = context.RouteData.Values["controller"] as string;
        if (string.Equals(controller, "Account", StringComparison.OrdinalIgnoreCase)) return;

        var path = context.HttpContext.Request.Path + context.HttpContext.Request.QueryString;
        context.Result = new RedirectToActionResult("Profile", "Account", new { returnUrl = path.ToString() });
    }

    public void OnActionExecuted(ActionExecutedContext context) { }
}
