using CadenceHub.Infrastructure.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CadenceHub.Tests;

/// <summary>Runs the real web app in memory, with an in-memory database instead of SQL Server.</summary>
public class CadenceHubWebFactory : WebApplicationFactory<Program>
{
    public const string AdminEmail = "test.admin@cadencehub.local";
    public const string AdminPassword = "TestAdmin12345";

    private readonly string _dbName = "cadencehub-tests-" + Guid.NewGuid();

    public string ImportFolder { get; } = Path.Combine(Path.GetTempPath(), "cadencehub-tests", Guid.NewGuid().ToString("N"));

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { Directory.Delete(ImportFolder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Seed:Admin:Email", AdminEmail);
        builder.UseSetting("Seed:Admin:Password", AdminPassword);
        builder.UseSetting("Hangfire:Enabled", "false");
        builder.UseSetting("Email:AllowTestMailbox", "true");
        builder.UseSetting("Telephony:Provider", "Test");
        builder.UseSetting("Imports:Folder", ImportFolder);

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
            services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(_dbName));
        });
    }
}
