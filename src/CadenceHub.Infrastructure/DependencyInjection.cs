using CadenceHub.Core.Abstractions;
using CadenceHub.Infrastructure.Cadences;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Infrastructure.Calls;
using CadenceHub.Infrastructure.Email;
using CadenceHub.Infrastructure.Imports;
using CadenceHub.Infrastructure.Identity;
using CadenceHub.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CadenceHub.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Registers the database, ASP.NET Core Identity and shared services.</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is missing.");

        services.AddDbContext<AppDbContext>(options =>
            options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure()));

        services
            .AddIdentity<AppUser, AppRole>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.SignIn.RequireConfirmedAccount = false;

                options.Password.RequiredLength = 10;
                options.Password.RequireDigit = true;
                options.Password.RequireUppercase = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireNonAlphanumeric = false;

                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                options.Lockout.AllowedForNewUsers = true;
            })
            .AddEntityFrameworkStores<AppDbContext>()
            .AddDefaultTokenProviders()
            .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>();

        services.AddSingleton<IClock, SystemClock>();

        services.AddScoped<CadenceEngine>();
        services.AddScoped<AssignmentService>();
        services.AddScoped<CadenceHub.Infrastructure.Api.ApiKeyService>();
        services.AddScoped<CadenceHub.Infrastructure.Reports.ReportService>();
        services.AddScoped<WaitStepJob>();
        services.AddScoped<ImportService>();
        services.AddScoped<ImportJobRunner>();
        services.Configure<ImportOptions>(configuration.GetSection("Imports"));

        // Email: Outlook through Microsoft Graph, plus a test mailbox for demos.
        services.Configure<MicrosoftOptions>(configuration.GetSection("Microsoft"));
        services.Configure<EmailOptions>(configuration.GetSection("Email"));
        services.AddMemoryCache();
        services.AddHttpClient(MicrosoftIdentityClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient(GraphMailProvider.HttpClientName, c =>
        {
            c.BaseAddress = new Uri("https://graph.microsoft.com/v1.0/");
            c.Timeout = TimeSpan.FromSeconds(60);
        });
        services.AddScoped<MicrosoftIdentityClient>();
        services.AddScoped<IMailProvider, GraphMailProvider>();
        services.AddScoped<IMailProvider, TestMailProvider>();
        services.AddScoped<EmailService>();
        services.AddSingleton<AppUrl>();
        services.AddScoped<CadenceHub.Infrastructure.Booking.BookingService>();
        services.AddScoped<EmailJobs>();

        // Calling (phase 3). The test provider keeps simulated calls in memory, so it's a singleton.
        services.Configure<TelephonyOptions>(configuration.GetSection(TelephonyOptions.Section));
        services.Configure<TwilioOptions>(configuration.GetSection(TwilioOptions.Section));
        services.AddHttpClient(TwilioTelephonyProvider.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<ITelephonyProvider, TestTelephonyProvider>();
        services.AddTransient<ITelephonyProvider, TwilioTelephonyProvider>();
        services.AddScoped<CallService>();
        services.AddScoped<CallJobs>();

        return services;
    }
}
