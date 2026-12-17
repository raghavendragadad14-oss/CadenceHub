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
        ["work-queue"] = new("work-queue", "Work queue", "Phase 1", "Your due email, call, LinkedIn and task steps for today."),
        ["leads"] = new("leads", "Leads", "Phase 1", "Lead list views, record pages and CSV or Excel import."),
        ["contacts"] = new("contacts", "Contacts", "Phase 1", "Contact records with cadence progress and the activity timeline."),
        ["accounts"] = new("accounts", "Accounts", "Phase 1", "Companies and the contacts that belong to them."),
        ["cadences"] = new("cadences", "Cadences", "Phase 1", "Build cadences, enrol prospects, pause and remove them."),
        ["templates"] = new("templates", "Templates", "Phase 1", "Email templates with merge fields, call scripts and LinkedIn notes."),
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
