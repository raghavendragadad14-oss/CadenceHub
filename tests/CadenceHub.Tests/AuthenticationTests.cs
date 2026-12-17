using System.Net;
using System.Text.RegularExpressions;
using CadenceHub.Core.Security;
using CadenceHub.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace CadenceHub.Tests;

public partial class AuthenticationTests(CadenceHubWebFactory factory) : IClassFixture<CadenceHubWebFactory>
{
    private HttpClient NewClient() =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Fact]
    public async Task Anonymous_user_is_sent_to_sign_in()
    {
        var response = await NewClient().GetAsync("/");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Account/Login", response.Headers.Location?.PathAndQuery);
    }

    [Fact]
    public async Task Sign_in_page_loads_for_anonymous_user()
    {
        var response = await NewClient().GetAsync("/Account/Login");

        response.EnsureSuccessStatusCode();
        Assert.Contains("Sign in", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Health_check_is_public()
    {
        var response = await NewClient().GetAsync("/health");

        response.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Seed_creates_roles_and_admin()
    {
        using var scope = factory.Services.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<AppRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

        foreach (var role in Roles.All)
        {
            Assert.True(await roles.RoleExistsAsync(role), $"Role {role} is missing");
        }

        var admin = await users.FindByEmailAsync(CadenceHubWebFactory.AdminEmail);
        Assert.NotNull(admin);
        Assert.True(await users.IsInRoleAsync(admin, Roles.Admin));
    }

    [Fact]
    public async Task Admin_can_sign_in_and_see_home_and_settings()
    {
        var client = NewClient();
        await SignInAsync(client, CadenceHubWebFactory.AdminEmail, CadenceHubWebFactory.AdminPassword);

        var home = await client.GetAsync("/");
        home.EnsureSuccessStatusCode();
        var html = await home.Content.ReadAsStringAsync();
        Assert.Contains("Open work queue", html);
        Assert.Contains("href=\"/settings\"", html);

        var settings = await client.GetAsync("/settings");
        settings.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Wrong_password_shows_error()
    {
        var client = NewClient();
        var response = await PostLoginAsync(client, CadenceHubWebFactory.AdminEmail, "WrongPassword1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("don&#x27;t match", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Rep_cannot_open_settings()
    {
        const string email = "rep@cadencehub.local";
        const string password = "RepPassword123";
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            if (await users.FindByEmailAsync(email) is null)
            {
                var rep = new AppUser { UserName = email, Email = email, FirstName = "Test", LastName = "Rep" };
                Assert.True((await users.CreateAsync(rep, password)).Succeeded);
                await users.AddToRoleAsync(rep, Roles.Rep);
            }
        }

        var client = NewClient();
        await SignInAsync(client, email, password);

        var home = await client.GetAsync("/");
        Assert.DoesNotContain("href=\"/settings\"", await home.Content.ReadAsStringAsync());

        var settings = await client.GetAsync("/settings");
        Assert.Equal(HttpStatusCode.Redirect, settings.StatusCode);
        Assert.StartsWith("/Account/AccessDenied", settings.Headers.Location?.PathAndQuery);
    }

    private static async Task SignInAsync(HttpClient client, string email, string password)
    {
        var response = await PostLoginAsync(client, email, password);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        // Carry the auth cookie into later requests.
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            foreach (var cookie in cookies)
            {
                client.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
            }
        }
    }

    private static async Task<HttpResponseMessage> PostLoginAsync(HttpClient client, string email, string password)
    {
        var page = await client.GetAsync("/Account/Login");
        var html = await page.Content.ReadAsStringAsync();
        var token = AntiforgeryTokenRegex().Match(html).Groups[1].Value;

        var request = new HttpRequestMessage(HttpMethod.Post, "/Account/Login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Email"] = email,
                ["Password"] = password,
                ["__RequestVerificationToken"] = token,
            }),
        };
        if (page.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            request.Headers.Add("Cookie", cookies.Select(c => c.Split(';')[0]));
        }

        return await client.SendAsync(request);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryTokenRegex();
}
