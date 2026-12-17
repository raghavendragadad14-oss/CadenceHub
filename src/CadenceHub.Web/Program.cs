using CadenceHub.Infrastructure.Calls;
using CadenceHub.Core.Abstractions;
using CadenceHub.Infrastructure;
using CadenceHub.Infrastructure.Cadences;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Infrastructure.Email;
using CadenceHub.Infrastructure.Imports;
using Microsoft.AspNetCore.DataProtection;
using CadenceHub.Web.Infrastructure;
using Hangfire;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Logging: console + daily rolling file under logs/ (settings in appsettings.json).
builder.Services.AddSerilog((services, logger) => logger
    .ReadFrom.Configuration(builder.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext());

builder.Services.AddInfrastructure(builder.Configuration);

// Encryption keys (used for cookies and stored mailbox tokens) live in the database,
// so they survive restarts and are shared by every server.
builder.Services.AddDataProtection()
    .PersistKeysToDbContext<AppDbContext>()
    .SetApplicationName("CadenceHub");

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();
builder.Services.AddScoped<UserDirectory>();
builder.Services.AddScoped<RecordPanels>();

// Uploaded import files live under App_Data/imports unless configured otherwise.
builder.Services.PostConfigure<ImportOptions>(o =>
{
    if (!Path.IsPathRooted(o.Folder))
    {
        o.Folder = Path.Combine(builder.Environment.ContentRootPath, o.Folder);
    }
});

// Background jobs (imports, wait steps). Turn off with Hangfire:Enabled=false, e.g. in tests.
var hangfireEnabled = builder.Configuration.GetValue("Hangfire:Enabled", true);
if (hangfireEnabled)
{
    builder.Services.AddHangfire(cfg => cfg
        .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
        .UseSimpleAssemblyNameTypeSerializer()
        .UseRecommendedSerializerSettings()
        .UseSqlServerStorage(builder.Configuration.GetConnectionString("DefaultConnection")));
    builder.Services.AddHangfireServer();
    builder.Services.AddScoped<IJobScheduler, HangfireJobScheduler>();
}
else
{
    builder.Services.AddScoped<IJobScheduler, InlineJobScheduler>();
}

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.LogoutPath = "/Account/Logout";
    options.AccessDeniedPath = "/Account/AccessDenied";
    options.Cookie.Name = "CadenceHub.Auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.SlidingExpiration = true;
    options.ExpireTimeSpan = TimeSpan.FromHours(10);
});

// Every page needs a signed-in user unless it is marked [AllowAnonymous].
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
});

builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/Home/StatusCode", "?code={0}");
app.UseSerilogRequestLogging();
app.UseHttpsRedirection();
app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets().AllowAnonymous();
app.MapHealthChecks("/health").AllowAnonymous();

// Module pages that later phases will build share one placeholder controller.
app.MapControllerRoute(
    name: "modules",
    pattern: "{module:regex(^(settings)$)}",
    defaults: new { controller = "Modules", action = "Index" });

app.MapControllerRoute(
    name: "reports",
    pattern: "reports/{action=Index}/{id?}",
    defaults: new { controller = "Reports" });

app.MapControllerRoute(
    name: "work-queue",
    pattern: "work-queue/{action=Index}/{id?}",
    defaults: new { controller = "WorkQueue" });

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

await DbSeeder.SeedAsync(app.Services);

if (hangfireEnabled)
{
    app.UseHangfireDashboard("/jobs", new DashboardOptions
    {
        Authorization = [new HangfireAdminFilter()],
        DashboardTitle = "CadenceHub background jobs",
        AppPath = "/",
    });

    app.Services.GetRequiredService<IRecurringJobManager>()
        .AddOrUpdate<WaitStepJob>("cadence-wait-steps", j => j.RunAsync(), Cron.Minutely());
    app.Services.GetRequiredService<IRecurringJobManager>()
        .AddOrUpdate<EmailJobs>("email-auto-send", j => j.AutoSendAsync(), Cron.Minutely());
    app.Services.GetRequiredService<IRecurringJobManager>()
        .AddOrUpdate<EmailJobs>("email-reply-sync", j => j.SyncRepliesAsync(), "*/2 * * * *");
    app.Services.GetRequiredService<IRecurringJobManager>()
        .AddOrUpdate<CallJobs>("call-status-sync", j => j.SyncAsync(), "*/5 * * * *");
}

app.Run();

/// <summary>Exposed so integration tests can start the app.</summary>
public partial class Program;
