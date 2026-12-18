using System.Security.Cryptography;
using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Entities;
using CadenceHub.Core.Security;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Infrastructure.Identity;
using CadenceHub.Web.Infrastructure;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

/// <summary>Admins add people, set their roles, reset passwords and deactivate leavers.</summary>
[Authorize(Roles = Roles.Admin)]
public class UsersController(UserManager<AppUser> userManager, AppDbContext db, IClock clock, ILogger<UsersController> logger) : AppController
{
    public override void OnActionExecuting(Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext context)
    {
        ViewData["ActiveNav"] = "settings";
        base.OnActionExecuting(context);
    }

    public async Task<IActionResult> Index(string show = "active")
    {
        var users = await userManager.Users.AsNoTracking()
            .Where(u => show == "all" || (show == "inactive" ? !u.IsActive : u.IsActive))
            .OrderBy(u => u.FirstName).ThenBy(u => u.LastName).ToListAsync();
        var roles = await RolesByUserAsync();
        var counts = await userManager.Users.GroupBy(u => u.IsActive).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        var openSteps = await db.StepTasks.Where(t => t.Status == StepTaskStatus.Open && t.Type != StepType.Wait)
            .GroupBy(t => t.AssignedToId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count);

        ViewData["Show"] = show;
        ViewData["Active"] = counts.FirstOrDefault(c => c.Key)?.Count ?? 0;
        ViewData["Inactive"] = counts.FirstOrDefault(c => !c.Key)?.Count ?? 0;
        return View(users.Select(u => new UserRow(
            u.Id, u.FullName, u.Email ?? "", roles.GetValueOrDefault(u.Id) ?? [], u.IsActive, u.MustChangePassword,
            u.LastSignInAtUtc is { } t ? User.ToLocal(t) : null, openSteps.GetValueOrDefault(u.Id), u.Id == UserId)).ToList());
    }

    public IActionResult Create() => View("Form", new UserForm { Roles = [Roles.Rep], TimeZoneId = "Asia/Kolkata" });

    [HttpPost]
    public async Task<IActionResult> Create(UserForm form)
    {
        Validate(form);
        if (await userManager.FindByEmailAsync(form.Email ?? "") is not null)
        {
            ModelState.AddModelError(nameof(form.Email), "Someone already uses that email.");
        }

        if (!ModelState.IsValid) return View("Form", form);

        var user = new AppUser
        {
            UserName = form.Email!.Trim(),
            Email = form.Email.Trim(),
            EmailConfirmed = true,
            FirstName = form.FirstName!.Trim(),
            LastName = form.LastName?.Trim() ?? "",
            TimeZoneId = form.TimeZoneId,
            CreatedAtUtc = clock.UtcNow,
            MustChangePassword = true,
        };
        var password = TemporaryPassword();
        var result = await userManager.CreateAsync(user, password);
        if (!result.Succeeded)
        {
            foreach (var e in result.Errors) ModelState.AddModelError("", e.Description);
            return View("Form", form);
        }

        await userManager.AddToRolesAsync(user, form.Roles.Distinct());
        logger.LogInformation("Admin {AdminId} added user {UserId}", UserId, user.Id);
        TempData["NewPassword"] = password;
        TempData["NewPasswordFor"] = user.FullName;
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Edit(Guid id)
    {
        var user = await userManager.FindByIdAsync(id.ToString());
        if (user is null) return NotFound();
        return View("Form", new UserForm
        {
            Id = user.Id, FirstName = user.FirstName, LastName = user.LastName, Email = user.Email,
            TimeZoneId = user.TimeZoneId, Roles = [.. await userManager.GetRolesAsync(user)], IsActive = user.IsActive,
        });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, UserForm form)
    {
        var user = await userManager.FindByIdAsync(id.ToString());
        if (user is null) return NotFound();
        form.Id = id;
        form.IsActive = user.IsActive;
        Validate(form);

        var other = await userManager.FindByEmailAsync(form.Email ?? "");
        if (other is not null && other.Id != id) ModelState.AddModelError(nameof(form.Email), "Someone already uses that email.");

        var current = await userManager.GetRolesAsync(user);
        if (current.Contains(Roles.Admin) && !form.Roles.Contains(Roles.Admin))
        {
            if (id == UserId) ModelState.AddModelError("", "You can't remove your own admin role. Ask another admin.");
            else if (await ActiveAdminCountAsync() <= 1) ModelState.AddModelError("", "CadenceHub needs at least one active admin.");
        }

        if (!ModelState.IsValid) return View("Form", form);

        user.FirstName = form.FirstName!.Trim();
        user.LastName = form.LastName?.Trim() ?? "";
        user.TimeZoneId = form.TimeZoneId;
        if (!string.Equals(user.Email, form.Email!.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            await userManager.SetEmailAsync(user, form.Email.Trim());
            await userManager.SetUserNameAsync(user, form.Email.Trim());
            user.EmailConfirmed = true;
        }

        await userManager.UpdateAsync(user);
        var wanted = form.Roles.Distinct().ToList();
        await userManager.RemoveFromRolesAsync(user, current.Except(wanted));
        await userManager.AddToRolesAsync(user, wanted.Except(current));
        // Role changes reach the user's open sessions within a minute.
        await userManager.UpdateSecurityStampAsync(user);

        Success($"{user.FullName} saved.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> ResetPassword(Guid id)
    {
        var user = await userManager.FindByIdAsync(id.ToString());
        if (user is null) return NotFound();
        if (id == UserId)
        {
            Error("Change your own password from My profile.");
            return RedirectToAction(nameof(Index));
        }

        var password = TemporaryPassword();
        await userManager.RemovePasswordAsync(user);
        await userManager.AddPasswordAsync(user, password);
        user.MustChangePassword = true;
        await userManager.SetLockoutEndDateAsync(user, null);
        await userManager.ResetAccessFailedCountAsync(user);
        await userManager.UpdateAsync(user);
        await userManager.UpdateSecurityStampAsync(user);
        logger.LogInformation("Admin {AdminId} reset the password of user {UserId}", UserId, user.Id);
        TempData["NewPassword"] = password;
        TempData["NewPasswordFor"] = user.FullName;
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Deactivate(Guid id)
    {
        var user = await userManager.FindByIdAsync(id.ToString());
        if (user is null) return NotFound();
        var others = (await userManager.Users.Where(u => u.IsActive && u.Id != id).OrderBy(u => u.FirstName).ToListAsync())
            .Select(u => (u.Id, u.FullName)).ToList();
        return View(new DeactivateViewModel
        {
            User = user,
            Others = others,
            OpenSteps = await db.StepTasks.CountAsync(t => t.AssignedToId == id && t.Status == StepTaskStatus.Open),
            LiveEnrollments = await db.CadenceEnrollments.CountAsync(e => e.AssignedToId == id && (e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused)),
            Leads = await db.Leads.CountAsync(l => l.OwnerId == id),
            Contacts = await db.Contacts.CountAsync(c => c.OwnerId == id),
            Accounts = await db.Accounts.CountAsync(a => a.OwnerId == id),
        });
    }

    [HttpPost, ActionName("Deactivate")]
    public async Task<IActionResult> DeactivateConfirmed(Guid id, Guid? reassignTo)
    {
        var user = await userManager.FindByIdAsync(id.ToString());
        if (user is null) return NotFound();
        if (id == UserId)
        {
            Error("You can't deactivate yourself.");
            return RedirectToAction(nameof(Index));
        }

        if (await userManager.IsInRoleAsync(user, Roles.Admin) && await ActiveAdminCountAsync() <= 1)
        {
            Error("CadenceHub needs at least one active admin.");
            return RedirectToAction(nameof(Index));
        }

        AppUser? target = null;
        if (reassignTo is { } tid)
        {
            target = await userManager.FindByIdAsync(tid.ToString());
            if (target is null || !target.IsActive || target.Id == id)
            {
                Error("Pick an active person to take over the work.");
                return RedirectToAction(nameof(Deactivate), new { id });
            }

            await ReassignAsync(id, target.Id);
        }

        user.IsActive = false;
        await userManager.UpdateAsync(user);
        // Signs them out of open sessions within a minute.
        await userManager.UpdateSecurityStampAsync(user);
        logger.LogInformation("Admin {AdminId} deactivated user {UserId}, work moved to {TargetId}", UserId, id, target?.Id);
        Success(target is null
            ? $"{user.FullName} can no longer sign in. Their records stay assigned to them."
            : $"{user.FullName} can no longer sign in. Their open work now belongs to {target.FullName}.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Reactivate(Guid id)
    {
        var user = await userManager.FindByIdAsync(id.ToString());
        if (user is null) return NotFound();
        user.IsActive = true;
        await userManager.UpdateAsync(user);
        Success($"{user.FullName} can sign in again.");
        return RedirectToAction(nameof(Index), new { show = "active" });
    }

    /// <summary>Moves a leaver's open steps, live cadence prospects, records and assignment rules to someone else.</summary>
    private async Task ReassignAsync(Guid from, Guid to)
    {
        await db.StepTasks.Where(t => t.AssignedToId == from && t.Status == StepTaskStatus.Open)
            .ForEachAsync(t => t.AssignedToId = to);
        await db.CadenceEnrollments.Where(e => e.AssignedToId == from && (e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused))
            .ForEachAsync(e => e.AssignedToId = to);
        await db.Leads.Where(l => l.OwnerId == from).ForEachAsync(l => l.OwnerId = to);
        await db.Contacts.Where(c => c.OwnerId == from).ForEachAsync(c => c.OwnerId = to);
        await db.Accounts.Where(a => a.OwnerId == from).ForEachAsync(a => a.OwnerId = to);
        foreach (var rule in await db.AssignmentRules.ToListAsync())
        {
            if (rule.AssignToUserId == from) rule.AssignToUserId = to;
            var turns = rule.RoundRobinUsers;
            if (turns.Contains(from))
            {
                rule.RoundRobinUsers = turns.Select(u => u == from ? to : u).Distinct().ToList();
                rule.RoundRobinNext = 0;
            }
        }

        await db.SaveChangesAsync();
    }

    private void Validate(UserForm form)
    {
        if (string.IsNullOrWhiteSpace(form.FirstName)) ModelState.AddModelError(nameof(form.FirstName), "Enter a first name");
        if (string.IsNullOrWhiteSpace(form.Email) || !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(form.Email.Trim()))
        {
            ModelState.AddModelError(nameof(form.Email), "Enter a valid work email");
        }

        form.Roles = form.Roles.Where(Roles.All.Contains).ToList();
        if (form.Roles.Count == 0) ModelState.AddModelError(nameof(form.Roles), "Pick at least one role");
        if (!TimeZones.IsKnown(form.TimeZoneId)) ModelState.AddModelError(nameof(form.TimeZoneId), "Pick a time zone");
    }

    private async Task<int> ActiveAdminCountAsync() =>
        (await userManager.GetUsersInRoleAsync(Roles.Admin)).Count(u => u.IsActive);

    private async Task<Dictionary<Guid, List<string>>> RolesByUserAsync() =>
        (await db.UserRoles.Join(db.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => new { ur.UserId, r.Name }).ToListAsync())
            .GroupBy(x => x.UserId).ToDictionary(g => g.Key, g => g.Select(x => x.Name!).ToList());

    /// <summary>A random temporary password that meets the password rules, without look-alike characters.</summary>
    public static string TemporaryPassword()
    {
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ", lower = "abcdefghijkmnpqrstuvwxyz", digits = "23456789";
        const string all = upper + lower + digits;
        var chars = new List<char>
        {
            upper[RandomNumberGenerator.GetInt32(upper.Length)],
            lower[RandomNumberGenerator.GetInt32(lower.Length)],
            digits[RandomNumberGenerator.GetInt32(digits.Length)],
        };
        while (chars.Count < 14) chars.Add(all[RandomNumberGenerator.GetInt32(all.Length)]);
        return new string([.. chars.OrderBy(_ => RandomNumberGenerator.GetInt32(1000))]);
    }
}
