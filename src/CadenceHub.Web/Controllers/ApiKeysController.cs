using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Entities;
using CadenceHub.Core.Security;
using CadenceHub.Infrastructure.Api;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

/// <summary>Admins create and revoke the keys other systems use to call /api/v1.</summary>
[Authorize(Roles = Roles.Admin)]
public class ApiKeysController(ApiKeyService keys, AppDbContext db, UserDirectory users, IClock clock) : AppController
{
    public async Task<IActionResult> Index()
    {
        ViewData["ActiveNav"] = "settings";
        var names = await users.AllAsync();
        var now = clock.UtcNow;
        var rows = (await db.ApiKeys.AsNoTracking().OrderBy(k => k.RevokedAtUtc != null).ThenByDescending(k => k.CreatedAtUtc).ToListAsync())
            .Select(k => new ApiKeyRow(k.Id, k.Name, k.Prefix, k.Access,
                names.TryGetValue(k.ActsAsUserId, out var u) ? u.Name : "Inactive user",
                User.ToLocal(k.CreatedAtUtc), k.LastUsedAtUtc is { } l ? User.ToLocal(l) : null,
                k.ExpiresAtUtc is { } e ? User.ToLocal(e) : null,
                k.RevokedAtUtc is not null ? "Revoked" : k.ExpiresAtUtc <= now ? "Expired" : "Active"))
            .ToList();
        ViewData["Users"] = await users.OptionsAsync(UserId);
        ViewData["BaseUrl"] = $"{Request.Scheme}://{Request.Host}";
        return View(rows);
    }

    [HttpPost]
    public async Task<IActionResult> Create(string name, ApiKeyAccess access, Guid actsAsUserId, int? expiresInDays)
    {
        if (!(await users.AllAsync()).ContainsKey(actsAsUserId))
        {
            Error("Pick an active user for the key to act as.");
            return RedirectToAction(nameof(Index));
        }

        await TryRunAsync(async () =>
        {
            var expires = expiresInDays is > 0 ? clock.UtcNow.AddDays(expiresInDays.Value) : (DateTime?)null;
            var (key, secret) = await keys.CreateAsync(name, access, actsAsUserId, UserId, expires);
            TempData["NewKey"] = secret;
            TempData["NewKeyName"] = key.Name;
        });
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Revoke(Guid id)
    {
        await TryRunAsync(async () =>
        {
            await keys.RevokeAsync(id);
            Success("Key revoked. Requests using it are refused from now on.");
        });
        return RedirectToAction(nameof(Index));
    }
}

public record ApiKeyRow(
    Guid Id, string Name, string Prefix, ApiKeyAccess Access, string ActsAs, DateTime Created, DateTime? LastUsed, DateTime? Expires, string State);
