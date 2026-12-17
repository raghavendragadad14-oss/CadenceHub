using CadenceHub.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Tests;

/// <summary>Email through the real pages, using the test mailbox.</summary>
public partial class Phase1FlowTests
{
    [Fact]
    public async Task Connect_test_mailbox_send_a_step_email_and_handle_a_reply()
    {
        var client = await SignedInClientAsync();
        Assert.Contains("Use a test mailbox", await client.GetStringAsync("/Mailbox"));
        await PostAsync(client, "/Mailbox", "/Mailbox/ConnectTest", new());
        Assert.Contains("Connected", await client.GetStringAsync("/Mailbox"));

        var templateId = IdFrom(await PostAsync(client, "/Templates/Create", "/Templates/Create", new()
        {
            ["Kind"] = "Email", ["Name"] = "Mail test", ["Subject"] = "Ideas for {Company}", ["Body"] = "Hi {FirstName}", ["IsActive"] = "true",
        }));
        var cadenceId = IdFrom(await PostAsync(client, "/Cadences/Create", "/Cadences/Create", new() { ["Name"] = "Mail cadence" }));
        await PostAsync(client, $"/Cadences/Details/{cadenceId}", $"/Cadences/AddStep/{cadenceId}", new()
        {
            ["Type"] = "Email", ["DelayDays"] = "0", ["Priority"] = "Normal", ["TemplateId"] = templateId.ToString(),
        });
        await PostAsync(client, $"/Cadences/Details/{cadenceId}", $"/Cadences/AddStep/{cadenceId}", new()
        {
            ["Type"] = "Task", ["DelayDays"] = "2", ["Priority"] = "Normal", ["Instructions"] = "Check in",
        });
        await PostAsync(client, $"/Cadences/Details/{cadenceId}", $"/Cadences/Activate/{cadenceId}", new());
        var leadId = IdFrom(await PostAsync(client, "/Leads/Create", "/Leads/Create", new()
        {
            ["FirstName"] = "Tara", ["LastName"] = "Mailtest", ["Company"] = "Delta Co", ["Email"] = "tara@delta.example",
            ["Status"] = "New", ["OwnerId"] = await AdminIdAsync(),
        }));
        await PostAsync(client, $"/Leads/Details/{leadId}", "/Cadences/Enroll", new() { ["CadenceId"] = cadenceId.ToString(), ["LeadIds"] = leadId.ToString() });

        // The step page offers Send; sending completes the step.
        var taskId = await WithDbAsync(db => db.StepTasks.Where(t => t.Enrollment!.LeadId == leadId).Select(t => t.Id).SingleAsync());
        Assert.Contains("Send email", await client.GetStringAsync($"/work-queue/Step/{taskId}"));
        await PostAsync(client, $"/work-queue/Step/{taskId}", $"/work-queue/SendEmail/{taskId}", new()
        {
            ["subject"] = "Ideas for Delta Co", ["body"] = "Hi Tara",
        });
        var sent = await WithDbAsync(db => db.EmailMessages.SingleAsync(m => m.LeadId == leadId));
        Assert.Equal(EmailStatus.Sent, sent.Status);
        Assert.Equal(StepTaskStatus.Completed, await WithDbAsync(db => db.StepTasks.Where(t => t.Id == taskId).Select(t => t.Status).SingleAsync()));

        // Simulate the prospect replying from the test outbox.
        Assert.Contains("Ideas for Delta Co", await client.GetStringAsync("/Mailbox/TestOutbox"));
        await PostAsync(client, "/Mailbox/TestOutbox", "/Mailbox/Simulate", new() { ["id"] = sent.Id.ToString(), ["kind"] = "reply", ["text"] = "Call me Friday" });

        var enrollment = await WithDbAsync(db => db.CadenceEnrollments.SingleAsync(e => e.LeadId == leadId));
        Assert.Equal(EnrollmentStatus.Completed, enrollment.Status);
        var record = await client.GetStringAsync($"/Leads/Details/{leadId}");
        Assert.Contains("Call me Friday", record);
        Assert.Contains("Follow up on Tara Mailtest", record);
    }

    [Fact]
    public async Task Editing_a_step_can_turn_on_auto_send()
    {
        var client = await SignedInClientAsync();
        var templateId = IdFrom(await PostAsync(client, "/Templates/Create", "/Templates/Create", new()
        {
            ["Kind"] = "Email", ["Name"] = "Auto test", ["Subject"] = "Hello {FirstName}", ["Body"] = "Hi", ["IsActive"] = "true",
        }));
        var cadenceId = IdFrom(await PostAsync(client, "/Cadences/Create", "/Cadences/Create", new() { ["Name"] = "Auto cadence" }));
        await PostAsync(client, $"/Cadences/Details/{cadenceId}", $"/Cadences/AddStep/{cadenceId}", new()
        {
            ["Type"] = "Email", ["DelayDays"] = "0", ["Priority"] = "Normal", ["TemplateId"] = templateId.ToString(),
        });
        var stepId = await WithDbAsync(db => db.CadenceSteps.Where(s => s.CadenceId == cadenceId).Select(s => s.Id).SingleAsync());

        await PostAsync(client, $"/Cadences/Details/{cadenceId}", $"/Cadences/UpdateStep/{cadenceId}", new()
        {
            ["Id"] = stepId.ToString(), ["Type"] = "Email", ["DelayDays"] = "1", ["Priority"] = "Normal",
            ["TemplateId"] = templateId.ToString(), ["AutoSend"] = "true",
        });

        var step = await WithDbAsync(db => db.CadenceSteps.SingleAsync(s => s.Id == stepId));
        Assert.True(step.AutoSend);
        Assert.Equal(1, step.DelayDays);
        Assert.Contains("Sends automatically", await client.GetStringAsync($"/Cadences/Details/{cadenceId}"));
    }

    [Fact]
    public async Task Compose_and_send_a_one_off_email()
    {
        var client = await SignedInClientAsync();
        await PostAsync(client, "/Mailbox", "/Mailbox/ConnectTest", new());
        var leadId = IdFrom(await PostAsync(client, "/Leads/Create", "/Leads/Create", new()
        {
            ["FirstName"] = "Omar", ["LastName"] = "Composetest", ["Company"] = "Echo Ltd", ["Email"] = "omar@echo.example",
            ["Status"] = "New", ["OwnerId"] = await AdminIdAsync(),
        }));

        var compose = $"/Emails/Compose?leadId={leadId}";
        Assert.Contains("omar@echo.example", await client.GetStringAsync(compose));
        await PostAsync(client, compose, "/Emails/Send", new()
        {
            ["leadId"] = leadId.ToString(), ["subject"] = "Quick hello", ["body"] = "Hi Omar,\n\nShort note.",
        });

        Assert.Contains("Quick hello", await client.GetStringAsync($"/Leads/Details/{leadId}"));
    }
}
