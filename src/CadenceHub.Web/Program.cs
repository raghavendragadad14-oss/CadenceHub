using System.Threading.RateLimiting;
using CadenceHub.Web.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Identity;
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

// Re-check the security stamp every minute, so deactivating a user or changing their roles
// takes effect on their open sessions quickly.
builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(1));

// API keys for other systems (/api/v1). Pages keep using the sign-in cookie.
builder.Services.AddAuthentication()
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationHandler.SchemeName, null);

// Every page needs a signed-in user unless it is marked [AllowAnonymous].
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
    .AddPolicy(ApiPolicies.Read, p => p.AddAuthenticationSchemes(ApiKeyAuthenticationHandler.SchemeName).RequireAuthenticatedUser())
    .AddPolicy(ApiPolicies.Write, p => p.AddAuthenticationSchemes(ApiKeyAuthenticationHandler.SchemeName).RequireAuthenticatedUser()
        .RequireClaim(ApiKeyAuthenticationHandler.AccessClaim, nameof(CadenceHub.Core.Entities.ApiKeyAccess.ReadWrite)));

// 120 API requests a minute per key (or per address when no key is sent).
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(ApiPolicies.RateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Request.Headers.Authorization.FirstOrDefault() ?? ctx.Request.Headers["X-Api-Key"].FirstOrDefault()
            ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("Api:RequestsPerMinute", 120), Window = TimeSpan.FromMinutes(1) }));
    // Public booking pages: 20 bookings or cancellations per 10 minutes from one address.
    o.AddPolicy("public-booking", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(10) }));
});

builder.Services.AddOpenApi("v1", o => o.ShouldInclude = d => d.RelativePath?.StartsWith("api/", StringComparison.Ordinal) == true);

builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
    options.Filters.Add(new PasswordChangeFilter());
})
// The API reads and writes enums as text ("Working", "Connected"), not numbers.
.AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>("database", tags: ["ready"]);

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

// Friendly error pages for people; the API answers with JSON.
app.UseWhen(ctx => !ctx.Request.Path.StartsWithSegments("/api"),
    branch => branch.UseStatusCodePagesWithReExecute("/Home/StatusCode", "?code={0}"));
app.UseSerilogRequestLogging();
app.UseHttpsRedirection();

// Links that leave the app (booking links in emails) need its public address; App:PublicUrl wins if set.
var appUrl = app.Services.GetRequiredService<CadenceHub.Infrastructure.AppUrl>();
app.Use((ctx, next) =>
{
    if (appUrl.Base is null && !ctx.Request.Path.StartsWithSegments("/health"))
    {
        appUrl.Observe($"{ctx.Request.Scheme}://{ctx.Request.Host}");
    }

    return next(ctx);
});
app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapStaticAssets().AllowAnonymous();
// Liveness: the process answers. Readiness: it can reach the database too.
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();

// The API description, for people building integrations: signed-in users or any API key.
app.MapOpenApi("/api/v1/openapi.json")
    .RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = $"{IdentityConstants.ApplicationScheme},{ApiKeyAuthenticationHandler.SchemeName}" });

app.MapControllerRoute(
    name: "settings",
    pattern: "settings",
    defaults: new { controller = "Settings", action = "Index" });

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
