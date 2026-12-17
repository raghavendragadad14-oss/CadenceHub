using CadenceHub.Core.Common;
using CadenceHub.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CadenceHub.Web.Controllers;

/// <summary>Shared helpers: flash messages, the current user, and turning business rule errors into messages.</summary>
public abstract class AppController : Controller
{
    protected Guid UserId => User.Id();

    protected void Success(string message) => TempData["Success"] = message;

    protected void Error(string message) => TempData["Error"] = message;

    /// <summary>Runs an action; a broken business rule becomes an error message instead of an error page.</summary>
    protected async Task<bool> TryRunAsync(Func<Task> action)
    {
        try
        {
            await action();
            return true;
        }
        catch (BusinessRuleException ex)
        {
            Error(ex.Message);
            return false;
        }
    }

    protected IActionResult BackOrHome(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : Redirect("/");

    protected IActionResult BackTo(string? returnUrl, string fallbackAction, object? routeValues = null) =>
        !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
            ? LocalRedirect(returnUrl)
            : RedirectToAction(fallbackAction, routeValues);
}
