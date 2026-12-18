using CadenceHub.Core.Security;
using CadenceHub.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CadenceHub.Infrastructure.Data;

/// <summary>
/// Applies database migrations, creates the roles and, when there are no users yet,
/// creates the first admin from the "Seed:Admin" configuration section.
/// </summary>
public static class DbSeeder
{
    public static async Task SeedAsync(IServiceProvider services, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DbSeeder));
        var db = sp.GetRequiredService<AppDbContext>();

        if (db.Database.IsRelational())
        {
            await db.Database.MigrateAsync(ct);
        }
        else
        {
            await db.Database.EnsureCreatedAsync(ct);
        }

        var roleManager = sp.GetRequiredService<RoleManager<AppRole>>();
        foreach (var role in Roles.All)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                await roleManager.CreateAsync(new AppRole(role));
                logger.LogInformation("Created role {Role}", role);
            }
        }

        var userManager = sp.GetRequiredService<UserManager<AppUser>>();
        if (await userManager.Users.AnyAsync(ct))
        {
            return;
        }

        var config = sp.GetRequiredService<IConfiguration>().GetSection("Seed:Admin");
        var email = config["Email"];
        var password = config["Password"];
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            logger.LogWarning("No users exist and Seed:Admin is not configured, so no admin was created.");
            return;
        }

        var admin = new AppUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FirstName = config["FirstName"] ?? "Admin",
            LastName = config["LastName"] ?? "User",
            // On a real server the first admin's password comes from a secret: make them replace it.
            MustChangePassword = config.GetValue("MustChangePassword", false),
        };

        var result = await userManager.CreateAsync(admin, password);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                "Could not create the seed admin: " + string.Join("; ", result.Errors.Select(e => e.Description)));
        }

        await userManager.AddToRolesAsync(admin, [Roles.Admin, Roles.CadenceCreator, Roles.Rep]);
        logger.LogInformation("Created seed admin {Email}", email);
    }
}
