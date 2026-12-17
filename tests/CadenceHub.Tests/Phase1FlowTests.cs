using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CadenceHub.Tests;

/// <summary>Drives the real pages end to end: templates, cadences, leads, work queue and import.</summary>
public partial class Phase1FlowTests(CadenceHubWebFactory factory) : IClassFixture<CadenceHubWebFactory>
{
    [Fact]
    public async Task Every_list_page_loads()
    {
        var client = await SignedInClientAsync();
        foreach (var url in new[]
                 {
                     "/", "/Leads", "/Leads?scope=all", "/Contacts", "/Accounts", "/Cadences", "/Cadences?show=archived",
                     "/Templates", "/Templates?kind=CallScript", "/work-queue", "/work-queue?when=upcoming", "/Imports",
                     "/Imports/New", "/Search?q=pr", "/Leads/Create", "/Contacts/Create", "/Accounts/Create",
                     "/Cadences/Create", "/Templates/Create",
                 })
        {
            var response = await client.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url} returned {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task Build_a_cadence_add_a_lead_and_work_the_step()
    {
        var client = await SignedInClientAsync();

        // Email template with merge fields.
        var templateId = IdFrom(await PostAsync(client, "/Templates/Create", "/Templates/Create", new()
        {
            ["Kind"] = "Email", ["Name"] = "Intro", ["Subject"] = "Hello {FirstName}", ["Body"] = "Hi {FirstName}, about {Company}.", ["IsActive"] = "true",
        }));

        // Cadence with an email step, then activate it.
        var cadenceId = IdFrom(await PostAsync(client, "/Cadences/Create", "/Cadences/Create", new() { ["Name"] = "Flow test cadence" }));
        await PostAsync(client, $"/Cadences/Details/{cadenceId}", $"/Cadences/AddStep/{cadenceId}", new()
        {
            ["Type"] = "Email", ["DelayDays"] = "0", ["Priority"] = "Normal", ["TemplateId"] = templateId.ToString(),
        });
        await PostAsync(client, $"/Cadences/Details/{cadenceId}", $"/Cadences/Activate/{cadenceId}", new());

        // A lead, added to the cadence from its record page.
        var leadId = IdFrom(await PostAsync(client, "/Leads/Create", "/Leads/Create", new()
        {
            ["FirstName"] = "Meera", ["LastName"] = "Flowtest", ["Company"] = "Orbit Labs", ["Email"] = "meera@orbit.example",
            ["Status"] = "New", ["OwnerId"] = await AdminIdAsync(),
        }));
        var leadPage = await client.GetStringAsync($"/Leads/Details/{leadId}");
        Assert.Contains("Add to cadence", leadPage);
        await PostAsync(client, $"/Leads/Details/{leadId}", "/Cadences/Enroll", new()
        {
            ["CadenceId"] = cadenceId.ToString(), ["LeadIds"] = leadId.ToString(), ["ReturnUrl"] = $"/Leads/Details/{leadId}",
        });

        // The step is in the work queue with the template filled in.
        Assert.Contains("Flowtest", await client.GetStringAsync("/work-queue"));
        var taskId = await WithDbAsync(db => db.StepTasks.Where(t => t.Enrollment!.LeadId == leadId).Select(t => t.Id).SingleAsync());
        var step = await client.GetStringAsync($"/work-queue/Step/{taskId}");
        Assert.Contains("Hello Meera", step);
        Assert.Contains("Hi Meera, about Orbit Labs.", step);

        // Mark it sent: the lead finishes the one-step cadence and the email is on the timeline.
        await PostAsync(client, $"/work-queue/Step/{taskId}", $"/work-queue/Complete/{taskId}", new()
        {
            ["outcome"] = "Sent", ["subject"] = "Hello Meera", ["body"] = "Hi Meera, about Orbit Labs.",
        });
        var status = await WithDbAsync(db => db.CadenceEnrollments.Where(e => e.LeadId == leadId).Select(e => e.Status).SingleAsync());
        Assert.Equal(EnrollmentStatus.Completed, status);
        var record = await client.GetStringAsync($"/Leads/Details/{leadId}");
        Assert.Contains("Hello Meera", record);
        Assert.Contains("Completed cadence", record);
    }

    [Fact]
    public async Task Import_a_csv_of_leads()
    {
        var client = await SignedInClientAsync();
        var csv = "First Name,Last Name,Company,Email\nAnil,Importone,Zen Co,anil@zen.example\nBina,Importtwo,Zen Co,bina@zen.example\nNo,,Zen Co,bad-email\n";

        // Upload.
        var page = await client.GetAsync("/Imports/New");
        var token = Token(await page.Content.ReadAsStringAsync());
        var form = new MultipartFormDataContent
        {
            { new StringContent(token), "__RequestVerificationToken" },
            { new StringContent("Lead"), "target" },
        };
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", "leads.csv");
        var upload = await client.PostAsync("/Imports/Upload", form);
        Assert.Equal(HttpStatusCode.Redirect, upload.StatusCode);
        var jobId = IdFrom(upload);

        // The suggested mapping is right; keep it and go on.
        var map = await client.GetStringAsync($"/Imports/Map/{jobId}");
        Assert.Contains("Anil", map);
        await PostAsync(client, $"/Imports/Map/{jobId}", $"/Imports/Map/{jobId}", new()
        {
            ["Target"] = "Lead", ["Fields[0]"] = "FirstName", ["Fields[1]"] = "LastName", ["Fields[2]"] = "Company", ["Fields[3]"] = "Email",
            ["DuplicateHandling"] = "Skip", ["OwnerId"] = await AdminIdAsync(), ["LeadSource"] = "Test import",
        });

        var preview = await client.GetStringAsync($"/Imports/Preview/{jobId}");
        Assert.Contains("Rows with errors", preview);

        // Tests run imports inline, so the job is finished when Start returns.
        await PostAsync(client, $"/Imports/Preview/{jobId}", $"/Imports/Start/{jobId}", new());
        var job = await WithDbAsync(db => db.ImportJobs.SingleAsync(j => j.Id == jobId));
        Assert.Equal(ImportStatus.Completed, job.Status);
        Assert.Equal(2, job.CreatedCount);
        Assert.Equal(1, job.ErrorCount);
        Assert.Equal(2, await WithDbAsync(db => db.Leads.CountAsync(l => l.LeadSource == "Test import")));

        var errors = await client.GetAsync($"/Imports/Errors/{jobId}");
        errors.EnsureSuccessStatusCode();
        Assert.Contains("bad-email", await errors.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Activity_panel_quick_actions_save_to_the_timeline()
    {
        var client = await SignedInClientAsync();
        var leadId = IdFrom(await PostAsync(client, "/Leads/Create", "/Leads/Create", new()
        {
            ["LastName"] = "Quickaction", ["Company"] = "Q Co", ["Status"] = "New", ["OwnerId"] = await AdminIdAsync(),
        }));
        var url = $"/Leads/Details/{leadId}";

        await PostAsync(client, url, "/Activities/LogCall", new() { ["LeadId"] = leadId.ToString(), ["Outcome"] = "NoAnswer", ["Body"] = "Try Friday", ["ReturnUrl"] = url });
        await PostAsync(client, url, "/Activities/NewTask", new() { ["LeadId"] = leadId.ToString(), ["Subject"] = "Send brochure", ["Due"] = "2030-01-15", ["ReturnUrl"] = url });
        await PostAsync(client, url, "/Activities/AddNote", new() { ["LeadId"] = leadId.ToString(), ["Body"] = "Met at expo", ["ReturnUrl"] = url });

        var page = await client.GetStringAsync(url);
        Assert.Contains("Try Friday", page);
        Assert.Contains("Send brochure", page);
        Assert.Contains("Met at expo", page);
    }

    // ---- helpers ----

    private async Task<HttpClient> SignedInClientAsync()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await PostAsync(client, "/Account/Login", "/Account/Login", new()
        {
            ["Email"] = CadenceHubWebFactory.AdminEmail, ["Password"] = CadenceHubWebFactory.AdminPassword,
        });
        Assert.Equal("/", response.Headers.Location?.OriginalString);
        return client;
    }

    /// <summary>Loads a page for its antiforgery token, posts a form, and expects a redirect.</summary>
    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string pageUrl, string postUrl, Dictionary<string, string> fields)
    {
        var page = await client.GetAsync(pageUrl);
        Assert.True(page.IsSuccessStatusCode, $"{pageUrl} returned {(int)page.StatusCode}");
        fields["__RequestVerificationToken"] = Token(await page.Content.ReadAsStringAsync());
        var response = await client.PostAsync(postUrl, new FormUrlEncodedContent(fields));
        Assert.True(response.StatusCode == HttpStatusCode.Redirect,
            $"POST {postUrl} returned {(int)response.StatusCode}: {Excerpt(await response.Content.ReadAsStringAsync())}");
        return response;
    }

    private static string Token(string html) => TokenRegex().Match(html).Groups[1].Value;

    private static Guid IdFrom(HttpResponseMessage redirect)
    {
        var location = redirect.Headers.Location!.OriginalString;
        return Guid.Parse(GuidRegex().Match(location).Value);
    }

    private async Task<string> AdminIdAsync() =>
        (await WithDbAsync(db => db.Users.Where(u => u.Email == CadenceHubWebFactory.AdminEmail).Select(u => u.Id).SingleAsync())).ToString();

    private async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        using var scope = factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private static string Excerpt(string html)
    {
        var errors = ValidationRegex().Matches(html).Select(m => m.Groups[1].Value.Trim()).Where(s => s.Length > 0);
        return string.Join(" | ", errors).Length > 0 ? string.Join(" | ", errors) : html[..Math.Min(html.Length, 300)];
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenRegex();

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidRegex();

    [GeneratedRegex("class=\"(?:text-danger[^\"]*|field-validation-error)\"[^>]*>([^<]*)<")]
    private static partial Regex ValidationRegex();
}
