using CadenceHub.Core.Security;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Mvc;

namespace CadenceHub.Web.Controllers;

/// <summary>
/// Placeholder pages for modules that later phases will build. Each one is replaced
/// by its own controller when that module is implemented.
/// </summary>
public class ModulesController : Controller
{
    private static readonly Dictionary<string, ModulePlaceholderViewModel> Modules = new()
    {
        ["reports"] = new("reports", "Reports", "Phase 5", "Cadence performance and rep activity."),
        ["settings"] = new("settings", "Settings", "Phase 6", "Users, roles, teams and integrations (Outlook, calling)."),
    };

    public IActionResult Index(string module)
    {
        if (!Modules.TryGetValue(module, out var model))
        {
            return NotFound();
        }

        if (module == "settings" && !User.IsInRole(Roles.Admin))
        {
            return Forbid();
        }

        ViewData["ActiveNav"] = module;
        return View(model);
    }
}
