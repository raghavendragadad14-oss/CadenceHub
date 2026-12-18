using System.Reflection;
using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Security;
using CadenceHub.Infrastructure.Calls;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Infrastructure.Email;
using CadenceHub.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CadenceHub.Web.Controllers;

/// <summary>The admin's starting point: people, rules, API access and the state of each integration.</summary>
[Authorize(Roles = Roles.Admin)]
public class SettingsController(
    AppDbContext db,
    UserManager<AppUser> users,
    IClock clock,
    IOptions<MicrosoftOptions> microsoft,
    IOptions<EmailOptions> email,
    IOptions<TelephonyOptions> telephony,
    IOptions<TwilioOptions> twilio,
    IConfiguration config,
    IWebHostEnvironment env) : AppController
{
    public async Task<IActionResult> Index()
    {
        ViewData["ActiveNav"] = "settings";
        var now = clock.UtcNow;
        var t = telephony.Value;
        var provider = t.Provider?.Trim() ?? "";
        var relational = db.Database.IsRelational();
        var applied = relational ? (await db.Database.GetAppliedMigrationsAsync()).ToList() : [];
        var pending = relational ? (await db.Database.GetPendingMigrationsAsync()).Count() : 0;

        return View(new SettingsViewModel
        {
            ActiveUsers = await users.Users.CountAsync(u => u.IsActive),
            InactiveUsers = await users.Users.CountAsync(u => !u.IsActive),
            ActiveRules = await db.AssignmentRules.CountAsync(r => r.IsActive),
            ActiveKeys = (await db.ApiKeys.AsNoTracking().ToListAsync()).Count(k => k.IsUsable(now)),
            ConnectedMailboxes = await db.MailboxConnections.CountAsync(m => m.Status == CadenceHub.Core.Entities.MailboxStatus.Connected),
            OutlookConfigured = microsoft.Value.IsConfigured,
            TestMailboxAllowed = email.Value.AllowTestMailbox,
            CallingProvider = provider.Length == 0 ? null : provider,
            TwilioConfigured = twilio.Value.IsConfigured,
            RecordCalls = t.RecordCalls,
            AllowedCountries = t.AllowedCountryCodes,
            BackgroundJobs = config.GetValue("Hangfire:Enabled", true),
            Environment = env.EnvironmentName,
            Version = typeof(SettingsController).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "dev",
            DatabaseVersion = applied.LastOrDefault() is { } last ? last[(last.IndexOf('_') + 1)..] : "none",
            PendingMigrations = pending,
        });
    }
}

public class SettingsViewModel
{
    public int ActiveUsers { get; init; }
    public int InactiveUsers { get; init; }
    public int ActiveRules { get; init; }
    public int ActiveKeys { get; init; }
    public int ConnectedMailboxes { get; init; }
    public bool OutlookConfigured { get; init; }
    public bool TestMailboxAllowed { get; init; }
    public string? CallingProvider { get; init; }
    public bool TwilioConfigured { get; init; }
    public bool RecordCalls { get; init; }
    public string[] AllowedCountries { get; init; } = [];
    public bool BackgroundJobs { get; init; }
    public string Environment { get; init; } = "";
    public string Version { get; init; } = "";
    public string DatabaseVersion { get; init; } = "";
    public int PendingMigrations { get; init; }
}
