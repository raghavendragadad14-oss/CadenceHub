using System.Diagnostics;
using CadenceHub.Infrastructure.Identity;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace CadenceHub.Web.Controllers;

public class HomeController(UserManager<AppUser> userManager) : Controller
{
    public async Task<IActionResult> Index()
    {
        var user = await userManager.GetUserAsync(User);
        ViewData["FirstName"] = user?.FirstName ?? "there";
        return View();
    }

    [AllowAnonymous]
    [IgnoreAntiforgeryToken]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error() =>
        View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });

    [AllowAnonymous]
    [IgnoreAntiforgeryToken]
    [Route("Home/StatusCode")]
    public new IActionResult StatusCode(int code)
    {
        Response.StatusCode = code;
        ViewData["Code"] = code;
        return View("StatusCode");
    }
}
