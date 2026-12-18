using CadenceHub.Core.Abstractions;
using CadenceHub.Infrastructure.Identity;
using CadenceHub.Web.Infrastructure;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace CadenceHub.Web.Controllers;

public class AccountController(
    SignInManager<AppUser> signInManager,
    UserManager<AppUser> userManager,
    IClock clock,
    ILogger<AccountController> logger) : Controller
{
    [AllowAnonymous]
    [HttpGet]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToLocal(returnUrl);
        }

        return View(new LoginViewModel { ReturnUrl = returnUrl });
    }

    [AllowAnonymous]
    [HttpPost]
    public async Task<IActionResult> Login(LoginViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var user = await userManager.FindByEmailAsync(model.Email);
        if (user is null || !user.IsActive)
        {
            ModelState.AddModelError(string.Empty, "That email and password don't match. Try again.");
            return View(model);
        }

        var result = await signInManager.PasswordSignInAsync(
            user, model.Password, model.RememberMe, lockoutOnFailure: true);

        if (result.Succeeded)
        {
            logger.LogInformation("User {UserId} signed in", user.Id);
            user.LastSignInAtUtc = clock.UtcNow;
            await userManager.UpdateAsync(user);
            if (user.MustChangePassword)
            {
                return RedirectToAction(nameof(Profile), new { returnUrl = model.ReturnUrl });
            }

            return RedirectToLocal(model.ReturnUrl);
        }

        if (result.IsLockedOut)
        {
            logger.LogWarning("User {UserId} is locked out", user.Id);
            ModelState.AddModelError(string.Empty, "Too many failed attempts. Try again in 15 minutes.");
            return View(model);
        }

        ModelState.AddModelError(string.Empty, "That email and password don't match. Try again.");
        return View(model);
    }

    [HttpPost]
    public async Task<IActionResult> Logout()
    {
        await signInManager.SignOutAsync();
        return RedirectToAction(nameof(Login));
    }

    [AllowAnonymous]
    [HttpGet]
    public IActionResult AccessDenied() => View();

    /// <summary>Your own details and password. Also where a new user picks their own password.</summary>
    [HttpGet]
    public async Task<IActionResult> Profile(string? returnUrl = null)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null) return Challenge();
        return View(new ProfileViewModel
        {
            FirstName = user.FirstName, LastName = user.LastName, TimeZoneId = user.TimeZoneId,
            Email = user.Email ?? "", MustChangePassword = user.MustChangePassword, ReturnUrl = returnUrl,
        });
    }

    [HttpPost]
    public async Task<IActionResult> Profile(ProfileViewModel model)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null) return Challenge();
        ModelState.Remove(nameof(model.Email));
        if (user.MustChangePassword)
        {
            ModelState.AddModelError("", "Pick a new password first.");
        }

        if (!TimeZones.IsKnown(model.TimeZoneId)) ModelState.AddModelError(nameof(model.TimeZoneId), "Pick a time zone");
        if (string.IsNullOrWhiteSpace(model.FirstName)) ModelState.AddModelError(nameof(model.FirstName), "Enter your first name");
        if (!ModelState.IsValid)
        {
            model.Email = user.Email ?? "";
            model.MustChangePassword = user.MustChangePassword;
            return View(model);
        }

        user.FirstName = model.FirstName!.Trim();
        user.LastName = model.LastName?.Trim() ?? "";
        user.TimeZoneId = model.TimeZoneId;
        await userManager.UpdateAsync(user);
        await signInManager.RefreshSignInAsync(user);
        TempData["Success"] = "Your details are saved.";
        return RedirectToAction(nameof(Profile));
    }

    [HttpPost]
    public async Task<IActionResult> ChangePassword(ChangePasswordViewModel model)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null) return Challenge();

        string? error = null;
        if (string.IsNullOrEmpty(model.NewPassword) || model.NewPassword != model.ConfirmPassword)
        {
            error = "The new passwords don't match.";
        }
        else if (model.NewPassword == model.CurrentPassword)
        {
            error = "Pick a password that's different from the current one.";
        }
        else
        {
            var result = await userManager.ChangePasswordAsync(user, model.CurrentPassword ?? "", model.NewPassword);
            if (!result.Succeeded)
            {
                error = string.Join(" ", result.Errors.Select(e => e.Code == "PasswordMismatch" ? "The current password isn't right." : e.Description));
            }
        }

        if (error is not null)
        {
            TempData["Error"] = error;
            return RedirectToAction(nameof(Profile), new { returnUrl = model.ReturnUrl });
        }

        var wasForced = user.MustChangePassword;
        user.MustChangePassword = false;
        await userManager.UpdateAsync(user);
        await signInManager.RefreshSignInAsync(user);
        logger.LogInformation("User {UserId} changed their password", user.Id);
        TempData["Success"] = "Password changed.";
        return wasForced ? RedirectToLocal(model.ReturnUrl) : RedirectToAction(nameof(Profile));
    }

    private IActionResult RedirectToLocal(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
            ? LocalRedirect(returnUrl)
            : RedirectToAction("Index", "Home");
}
