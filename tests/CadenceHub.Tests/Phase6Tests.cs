using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Api;
using CadenceHub.Web.Controllers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CadenceHub.Tests;

public class ApiKeyServiceTests
{
    [Fact]
    public async Task Keys_are_stored_as_hashes_and_stop_working_when_revoked_or_expired()
    {
        using var t = new TestDb();
        var service = new ApiKeyService(t.Db, t.Clock);

        var (key, secret) = await service.CreateAsync("Website", ApiKeyAccess.ReadWrite, t.UserId, t.UserId, TestDb.Monday.AddDays(30));

        Assert.StartsWith("chk_", secret);
        Assert.Equal(47, secret.Length);
        Assert.DoesNotContain(secret, key.Hash);
        Assert.Equal(ApiKeyService.HashOf(secret), key.Hash);
        Assert.Equal(key.Id, (await service.FindUsableAsync(secret))?.Id);
        Assert.Equal(TestDb.Monday, key.LastUsedAtUtc);
        Assert.Null(await service.FindUsableAsync(secret + "x"));
        Assert.Null(await service.FindUsableAsync("not-a-key"));

        t.Clock.UtcNow = TestDb.Monday.AddDays(31);
        Assert.Null(await service.FindUsableAsync(secret));

        t.Clock.UtcNow = TestDb.Monday;
        await service.RevokeAsync(key.Id);
        Assert.Null(await service.FindUsableAsync(secret));
    }

    [Fact]
    public void Temporary_passwords_meet_the_password_rules()
    {
        for (var i = 0; i < 50; i++)
        {
            var p = UsersController.TemporaryPassword();
            Assert.Equal(14, p.Length);
            Assert.Contains(p, char.IsUpper);
            Assert.Contains(p, char.IsLower);
            Assert.Contains(p, char.IsDigit);
        }
    }
}

/// <summary>Users, settings and the API through the real app.</summary>
public partial class Phase1FlowTests
{
    [Fact]
    public async Task Admins_add_users_who_must_pick_a_password_and_can_be_deactivated()
    {
        var admin = await SignedInClientAsync();
        Assert.Contains("Integrations", await admin.GetStringAsync("/settings"));

        // Add a rep: the temporary password is shown once.
        var email = $"rep.{Guid.NewGuid():N}@cadencehub.local";
        await PostAsync(admin, "/Users/Create", "/Users/Create", new()
        {
            ["FirstName"] = "Neha", ["LastName"] = "Rep", ["Email"] = email, ["TimeZoneId"] = "Asia/Kolkata", ["Roles"] = "Rep",
        });
        var list = await admin.GetStringAsync("/Users");
        var temp = Regex.Match(list, "id=\"temp-pw\">([^<]+)<").Groups[1].Value;
        Assert.Equal(14, temp.Length);
        Assert.DoesNotContain(temp, await admin.GetStringAsync("/Users")); // shown only once
        var repId = await WithDbAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync());

        // The rep signs in and is sent to pick a password before anything else.
        var rep = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var login = await PostAsync(rep, "/Account/Login", "/Account/Login", new() { ["Email"] = email, ["Password"] = temp });
        Assert.StartsWith("/Account/Profile", login.Headers.Location?.OriginalString);
        var blocked = await rep.GetAsync("/Leads");
        Assert.Equal(HttpStatusCode.Redirect, blocked.StatusCode);
        Assert.StartsWith("/Account/Profile", blocked.Headers.Location?.OriginalString);
        await PostAsync(rep, "/Account/Profile", "/Account/ChangePassword", new()
        {
            ["CurrentPassword"] = temp, ["NewPassword"] = "NewRepPass123", ["ConfirmPassword"] = "NewRepPass123",
        });
        Assert.Equal(HttpStatusCode.OK, (await rep.GetAsync("/Leads")).StatusCode);
        var notAdmin = await rep.GetAsync("/Users");
        Assert.Contains("/Account/AccessDenied", notAdmin.Headers.Location?.OriginalString);

        // The rep owns a lead; deactivating them hands it to the admin.
        var leadId = await WithDbAsync(async db =>
        {
            var lead = new Lead { LastName = "Handover", Company = "H Co", OwnerId = repId };
            db.Leads.Add(lead);
            await db.SaveChangesAsync();
            return lead.Id;
        });
        Assert.Contains("1 leads", await admin.GetStringAsync($"/Users/Deactivate/{repId}"));
        await PostAsync(admin, $"/Users/Deactivate/{repId}", $"/Users/Deactivate/{repId}", new() { ["reassignTo"] = await AdminIdAsync() });
        Assert.Equal(Guid.Parse(await AdminIdAsync()), await WithDbAsync(db => db.Leads.Where(l => l.Id == leadId).Select(l => l.OwnerId).SingleAsync()));
        Assert.False(await WithDbAsync(db => db.Users.Where(u => u.Id == repId).Select(u => u.IsActive).SingleAsync()));

        // Admins can't deactivate themselves.
        await PostAsync(admin, "/Users", $"/Users/Deactivate/{await AdminIdAsync()}", new());
        Assert.True(await WithDbAsync(db => db.Users.Where(u => u.Email == CadenceHubWebFactory.AdminEmail).Select(u => u.IsActive).SingleAsync()));
    }

    [Fact]
    public async Task Api_keys_control_what_other_systems_can_do()
    {
        var admin = await SignedInClientAsync();
        var adminId = await AdminIdAsync();
        await PostAsync(admin, "/ApiKeys", "/ApiKeys/Create", new() { ["name"] = "Website", ["access"] = "ReadWrite", ["actsAsUserId"] = adminId, ["expiresInDays"] = "30" });
        var writeKey = Regex.Match(await admin.GetStringAsync("/ApiKeys"), "id=\"new-key\">([^<]+)<").Groups[1].Value;
        await PostAsync(admin, "/ApiKeys", "/ApiKeys/Create", new() { ["name"] = "Reporting", ["access"] = "Read", ["actsAsUserId"] = adminId });
        var readKey = Regex.Match(await admin.GetStringAsync("/ApiKeys"), "id=\"new-key\">([^<]+)<").Groups[1].Value;
        Assert.StartsWith("chk_", writeKey);
        Assert.StartsWith("chk_", readKey);

        var api = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // No key: JSON 401, not the sign-in page.
        var anonymous = await api.GetAsync("/api/v1/leads");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal("application/json", anonymous.Content.Headers.ContentType?.MediaType);

        // Write key: create, refuse a duplicate, change, enroll, log activity.
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", writeKey);
        var email = $"api.{Guid.NewGuid():N}@example.com";
        var created = await api.PostAsJsonAsync("/api/v1/leads", new { firstName = "Api", lastName = "Lead", company = "Api Co", email, leadSource = "Website" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var lead = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("lead");
        var leadId = lead.GetProperty("id").GetGuid();
        Assert.Equal(adminId, lead.GetProperty("ownerId").GetString());

        var duplicate = await api.PostAsJsonAsync("/api/v1/leads", new { lastName = "Again", company = "Api Co", email });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(leadId, (await duplicate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("existingId").GetGuid());

        var invalid = await api.PostAsJsonAsync("/api/v1/leads", new { firstName = "No last name" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var patched = await api.PatchAsJsonAsync($"/api/v1/leads/{leadId}", new { title = "CTO", status = "Working", leadSource = "" });
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        var after = await patched.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("CTO", after.GetProperty("title").GetString());
        Assert.Equal("Working", after.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("leadSource").ValueKind);
        Assert.Equal("Api", after.GetProperty("firstName").GetString());

        var found = await api.GetFromJsonAsync<JsonElement>($"/api/v1/leads?email={Uri.EscapeDataString(email)}");
        Assert.Equal(1, found.GetProperty("total").GetInt32());

        var contact = await api.PostAsJsonAsync("/api/v1/contacts", new { firstName = "Con", lastName = "Tact", accountName = "Api Account Ltd" });
        Assert.Equal(HttpStatusCode.Created, contact.StatusCode);
        Assert.Equal("Api Account Ltd", (await contact.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accountName").GetString());

        var cadenceId = await WithDbAsync(async db =>
        {
            var c = new Cadence { Name = "API cadence", Status = CadenceStatus.Active, OwnerId = Guid.Parse(adminId) };
            c.Steps.Add(new CadenceStep { Order = 1, Type = StepType.Task, Name = "Research" });
            db.Cadences.Add(c);
            await db.SaveChangesAsync();
            return c.Id;
        });
        Assert.Contains((await api.GetFromJsonAsync<JsonElement>("/api/v1/cadences")).EnumerateArray(), c => c.GetProperty("id").GetGuid() == cadenceId);
        var enrolled = await api.PostAsJsonAsync($"/api/v1/cadences/{cadenceId}/enrollments", new { leadIds = new[] { leadId, Guid.NewGuid() } });
        var result = await enrolled.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, result.GetProperty("enrolled").GetInt32());
        Assert.Equal(1, result.GetProperty("notFound").GetInt32());

        var note = await api.PostAsJsonAsync("/api/v1/activities", new { type = "Note", leadId, body = "Filled in the website form" });
        Assert.Equal(HttpStatusCode.Created, note.StatusCode);
        var timeline = await api.GetFromJsonAsync<JsonElement>($"/api/v1/activities?leadId={leadId}");
        Assert.Contains(timeline.EnumerateArray(), a => a.GetProperty("body").GetString() == "Filled in the website form");
        Assert.Contains((await api.GetFromJsonAsync<JsonElement>("/api/v1/users")).EnumerateArray(), u => u.GetProperty("id").GetString() == adminId);

        // The API description needs a key or a sign-in.
        var openApi = await api.GetStringAsync("/api/v1/openapi.json");
        Assert.Contains("/api/v1/leads", openApi);
        Assert.DoesNotContain("/Leads/Create", openApi);

        // Read key: can read, can't write.
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", readKey);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"/api/v1/leads/{leadId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.PostAsJsonAsync("/api/v1/leads", new { lastName = "X", company = "Y" })).StatusCode);

        // Revoked keys stop working.
        var readKeyId = await WithDbAsync(db => db.ApiKeys.Where(k => k.Name == "Reporting").Select(k => k.Id).FirstAsync());
        await PostAsync(admin, "/ApiKeys", $"/ApiKeys/Revoke/{readKeyId}", new());
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.GetAsync($"/api/v1/leads/{leadId}")).StatusCode);

        // Cookies don't open the API.
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("/api/v1/leads")).StatusCode);
    }

    [Fact]
    public async Task Health_checks_answer_without_signing_in()
    {
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
    }
}
