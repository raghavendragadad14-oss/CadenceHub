using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Cadences;
using CadenceHub.Infrastructure.Identity;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Tests;

public class BranchingTests
{
    private static async Task<(TestDb T, Cadence Cadence, CadenceEnrollment Enrollment)> StartAsync()
    {
        var t = new TestDb();
        var lead = t.AddLead();
        var cadence = t.AddCadence(CadenceStatus.Active, (StepType.Call, 0), (StepType.Email, 1), (StepType.Call, 2), (StepType.Task, 0));
        await t.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(lead.Id)], t.UserId);
        return (t, cadence, t.Db.CadenceEnrollments.Single());
    }

    private static CadenceStep Step(Cadence c, int order) => c.Steps.Single(s => s.Order == order);

    private static void Branch(TestDb t, CadenceStep from, StepOutcome outcome, BranchAction action, CadenceStep? to = null)
    {
        t.Db.StepBranches.Add(new StepBranch { CadenceStepId = from.Id, Outcome = outcome, Action = action, TargetStepId = to?.Id });
        t.Db.SaveChanges();
    }

    [Fact]
    public async Task A_branch_can_end_the_cadence()
    {
        var (t, cadence, enrollment) = await StartAsync();
        using var _ = t;
        Branch(t, Step(cadence, 1), StepOutcome.Connected, BranchAction.EndCadence);

        await t.Engine.CompleteTaskAsync(t.OpenTask(enrollment.Id).Id, StepOutcome.Connected, null, null, t.UserId);

        Assert.Equal(EnrollmentStatus.Completed, enrollment.Status);
        Assert.Equal("Branch: Connected", enrollment.EndReason);
        Assert.DoesNotContain(t.Db.StepTasks, x => x.Status == StepTaskStatus.Open);
        Assert.Contains(t.Db.Activities, a => a.Subject == "Completed cadence \"Outbound\" (Connected)");
    }

    [Fact]
    public async Task A_branch_can_jump_to_a_later_step()
    {
        var (t, cadence, enrollment) = await StartAsync();
        using var _ = t;
        Branch(t, Step(cadence, 1), StepOutcome.NoAnswer, BranchAction.GoToStep, Step(cadence, 3));

        await t.Engine.CompleteTaskAsync(t.OpenTask(enrollment.Id).Id, StepOutcome.NoAnswer, null, null, t.UserId);

        var next = t.OpenTask(enrollment.Id);
        Assert.Equal(3, next.StepOrder);
        Assert.Equal(TestDb.Monday.AddDays(2), next.DueAtUtc);
        Assert.Contains(t.Db.Activities, a => a.Subject != null && a.Subject.StartsWith("Went to step 3"));
    }

    [Fact]
    public async Task Outcomes_without_a_branch_go_to_the_next_step()
    {
        var (t, cadence, enrollment) = await StartAsync();
        using var _ = t;
        Branch(t, Step(cadence, 1), StepOutcome.Connected, BranchAction.EndCadence);

        await t.Engine.CompleteTaskAsync(t.OpenTask(enrollment.Id).Id, StepOutcome.LeftVoicemail, null, null, t.UserId);

        Assert.Equal(2, t.OpenTask(enrollment.Id).StepOrder);
        Assert.Equal(EnrollmentStatus.Active, enrollment.Status);
    }

    [Fact]
    public async Task A_branch_that_points_backwards_is_ignored()
    {
        var (t, cadence, enrollment) = await StartAsync();
        using var _ = t;
        await t.Engine.CompleteTaskAsync(t.OpenTask(enrollment.Id).Id, StepOutcome.Connected, null, null, t.UserId);
        t.Clock.UtcNow = t.Clock.UtcNow.AddDays(7);
        await t.Engine.CompleteTaskAsync(t.OpenTask(enrollment.Id).Id, StepOutcome.Sent, null, null, t.UserId);
        Branch(t, Step(cadence, 3), StepOutcome.NoAnswer, BranchAction.GoToStep, Step(cadence, 1));

        t.Clock.UtcNow = t.Clock.UtcNow.AddDays(7);
        await t.Engine.CompleteTaskAsync(t.OpenTask(enrollment.Id).Id, StepOutcome.NoAnswer, null, null, t.UserId);

        Assert.Equal(4, t.OpenTask(enrollment.Id).StepOrder);
    }

    [Fact]
    public void Only_call_and_linkedin_steps_can_branch()
    {
        Assert.Contains(StepOutcome.Connected, CadenceStep.BranchOutcomes(StepType.Call));
        Assert.Contains(StepOutcome.NotOnLinkedIn, CadenceStep.BranchOutcomes(StepType.LinkedIn));
        Assert.Empty(CadenceStep.BranchOutcomes(StepType.Email));
        Assert.Empty(CadenceStep.BranchOutcomes(StepType.Wait));
    }
}

public class AssignmentRuleTests
{
    private static Guid AddUser(TestDb t, string name, bool active = true)
    {
        var user = new AppUser { Id = Guid.NewGuid(), FirstName = name, UserName = name, IsActive = active };
        t.Db.Users.Add(user);
        t.Db.SaveChanges();
        return user.Id;
    }

    private static AssignmentRule AddRule(TestDb t, string name, int order, Guid? user = null, IEnumerable<Guid>? turns = null,
        bool active = true, Guid? cadenceId = null, params (RuleField Field, RuleOperator Op, string? Value)[] conditions)
    {
        var rule = new AssignmentRule
        {
            Name = name, SortOrder = order, IsActive = active, CadenceId = cadenceId,
            Mode = turns is null ? AssignMode.SpecificUser : AssignMode.RoundRobin,
            AssignToUserId = user,
            Conditions = conditions.Select(c => new AssignmentCondition { Field = c.Field, Operator = c.Op, Value = c.Value }).ToList(),
        };
        if (turns is not null) rule.RoundRobinUsers = turns.ToList();
        t.Db.AssignmentRules.Add(rule);
        t.Db.SaveChanges();
        return rule;
    }

    private static Lead NewLead(string? source = null, string? country = null, string? email = null, string? title = null) =>
        new() { LastName = "Test", Company = "Acme", LeadSource = source, Country = country, Email = email, Title = title };

    [Fact]
    public async Task The_first_rule_whose_conditions_all_match_wins()
    {
        using var t = new TestDb();
        var asha = AddUser(t, "Asha");
        var vikram = AddUser(t, "Vikram");
        var neha = AddUser(t, "Neha");
        AddRule(t, "Off rule", 0, user: neha, active: false);
        AddRule(t, "Web India", 1, user: asha, conditions: [(RuleField.LeadSource, RuleOperator.IsAnyOf, "Website"), (RuleField.Country, RuleOperator.IsAnyOf, "India, Sri Lanka")]);
        AddRule(t, "Catch-all", 2, user: vikram);
        var service = new AssignmentService(t.Db, t.Clock);

        var indian = NewLead("website", "india");
        var match = await service.AssignAsync(indian);
        var other = NewLead("Website", "Germany");
        var second = await service.AssignAsync(other);
        await t.Db.SaveChangesAsync();

        Assert.Equal("Web India", match!.RuleName);
        Assert.Equal(asha, indian.OwnerId);
        Assert.Equal("Catch-all", second!.RuleName);
        Assert.Equal(vikram, other.OwnerId);
        Assert.Equal(1, t.Db.AssignmentRules.Single(r => r.Name == "Web India").MatchCount);
    }

    [Fact]
    public async Task Round_robin_takes_turns_and_skips_inactive_people()
    {
        using var t = new TestDb();
        var a = AddUser(t, "A");
        var gone = AddUser(t, "Gone", active: false);
        var c = AddUser(t, "C");
        AddRule(t, "Turns", 1, turns: [a, gone, c]);
        var service = new AssignmentService(t.Db, t.Clock);

        var owners = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            var lead = NewLead();
            await service.AssignAsync(lead);
            owners.Add(lead.OwnerId);
        }

        Assert.Equal([a, c, a, c], owners);
    }

    [Fact]
    public async Task A_rule_whose_person_left_is_skipped_and_no_match_keeps_the_owner()
    {
        using var t = new TestDb();
        var gone = AddUser(t, "Gone", active: false);
        AddRule(t, "Left", 1, user: gone);
        var service = new AssignmentService(t.Db, t.Clock);
        var lead = NewLead();
        lead.OwnerId = t.UserId;

        Assert.Null(await service.AssignAsync(lead));
        Assert.Equal(t.UserId, lead.OwnerId);
    }

    [Theory]
    [InlineData(RuleField.EmailDomain, RuleOperator.IsAnyOf, "nexa.in", true)]
    [InlineData(RuleField.EmailDomain, RuleOperator.IsAnyOf, "other.com", false)]
    [InlineData(RuleField.Title, RuleOperator.Contains, "director, head", true)]
    [InlineData(RuleField.Title, RuleOperator.Contains, "vp", false)]
    [InlineData(RuleField.City, RuleOperator.IsBlank, null, true)]
    [InlineData(RuleField.City, RuleOperator.IsNotBlank, null, false)]
    [InlineData(RuleField.Country, RuleOperator.IsAnyOf, " India ,Nepal", true)]
    public void Conditions_compare_ignoring_case(RuleField field, RuleOperator op, string? value, bool expected)
    {
        var lead = NewLead(country: "india", email: "priya@Nexa.in", title: "Head of Sales");
        var condition = new AssignmentCondition { Field = field, Operator = op, Value = value };

        Assert.Equal(expected, AssignmentService.Matches(condition, AssignmentService.FieldValue(field, lead)));
    }
}

/// <summary>Branches and assignment rules through the real pages.</summary>
public partial class Phase1FlowTests
{
    [Fact]
    public async Task Cadence_builder_saves_branches_and_rules_assign_new_leads()
    {
        var client = await SignedInClientAsync();
        var admin = await AdminIdAsync();

        // A call step whose "Connected" result ends the cadence.
        var cadenceId = IdFrom(await PostAsync(client, "/Cadences/Create", "/Cadences/Create", new() { ["Name"] = "Branchy" }));
        foreach (var type in new[] { "Call", "Task", "Task" })
        {
            await PostAsync(client, $"/Cadences/Details/{cadenceId}", $"/Cadences/AddStep/{cadenceId}", new()
            {
                ["Type"] = type, ["DelayDays"] = "0", ["Priority"] = "Normal", ["Instructions"] = "Do it",
            });
        }

        var steps = await WithDbAsync(db => db.CadenceSteps.Where(s => s.CadenceId == cadenceId).OrderBy(s => s.Order).Select(s => s.Id).ToListAsync());
        var details = await client.GetStringAsync($"/Cadences/Details/{cadenceId}");
        Assert.Contains("Branching: after this step", details);
        await PostAsync(client, $"/Cadences/Details/{cadenceId}", $"/Cadences/UpdateStep/{cadenceId}", new()
        {
            ["Id"] = steps[0].ToString(), ["Type"] = "Call", ["DelayDays"] = "0", ["Priority"] = "Normal", ["Instructions"] = "Do it",
            ["Branches[Connected]"] = "end", ["Branches[NoAnswer]"] = steps[2].ToString(), ["Branches[LeftVoicemail]"] = "next",
        });
        var saved = await WithDbAsync(db => db.StepBranches.Where(b => b.CadenceStepId == steps[0]).ToListAsync());
        Assert.Equal(2, saved.Count);
        details = await client.GetStringAsync($"/Cadences/Details/{cadenceId}");
        Assert.Contains("end the cadence", details);
        Assert.Contains("go to step 3", details);
        await PostAsync(client, $"/Cadences/Details/{cadenceId}", $"/Cadences/Activate/{cadenceId}", new());

        // A rule for one lead source that assigns to the admin and starts the cadence.
        var form = await client.GetStringAsync("/AssignmentRules/Create");
        Assert.Contains("Take turns", form);
        await PostAsync(client, "/AssignmentRules/Create", "/AssignmentRules/Create", new()
        {
            ["Name"] = "Partner leads", ["IsActive"] = "true",
            ["Conditions[0].Field"] = "LeadSource", ["Conditions[0].Operator"] = "IsAnyOf", ["Conditions[0].Value"] = "Partner-P4",
            ["Mode"] = "SpecificUser", ["AssignToUserId"] = admin, ["CadenceId"] = cadenceId.ToString(),
        });
        var list = await client.GetStringAsync("/AssignmentRules");
        Assert.Contains("Partner leads", list);
        Assert.Contains("Lead source is Partner-P4", list);

        Assert.Contains("Assign using the assignment rules", await client.GetStringAsync("/Leads/Create"));
        var leadId = IdFrom(await PostAsync(client, "/Leads/Create", "/Leads/Create", new()
        {
            ["LastName"] = "Ruled", ["Company"] = "P4 Ltd", ["LeadSource"] = "partner-p4", ["Status"] = "New",
            ["OwnerId"] = admin, ["UseAssignmentRules"] = "true",
        }));
        var enrollment = await WithDbAsync(db => db.CadenceEnrollments.SingleAsync(e => e.LeadId == leadId));
        Assert.Equal(cadenceId, enrollment.CadenceId);
        Assert.Equal(1, await WithDbAsync(db => db.AssignmentRules.Where(r => r.Name == "Partner leads").Select(r => r.MatchCount).SingleAsync()));

        // Rules are admin-only and settings links to them.
        Assert.Contains("/AssignmentRules", await client.GetStringAsync("/settings"));
    }

    [Fact]
    public async Task Imports_can_assign_new_leads_with_rules()
    {
        var client = await SignedInClientAsync();
        var admin = await AdminIdAsync();
        var cadenceId = IdFrom(await PostAsync(client, "/Cadences/Create", "/Cadences/Create", new() { ["Name"] = "Bhutan outreach" }));
        await PostAsync(client, $"/Cadences/Details/{cadenceId}", $"/Cadences/AddStep/{cadenceId}", new()
        {
            ["Type"] = "Task", ["DelayDays"] = "0", ["Priority"] = "Normal", ["Instructions"] = "Research",
        });
        await PostAsync(client, $"/Cadences/Details/{cadenceId}", $"/Cadences/Activate/{cadenceId}", new());
        await PostAsync(client, "/AssignmentRules/Create", "/AssignmentRules/Create", new()
        {
            ["Name"] = "Bhutan", ["IsActive"] = "true",
            ["Conditions[0].Field"] = "Country", ["Conditions[0].Operator"] = "IsAnyOf", ["Conditions[0].Value"] = "BhutanP4",
            ["Mode"] = "SpecificUser", ["AssignToUserId"] = admin, ["CadenceId"] = cadenceId.ToString(),
        });

        var csv = "Last Name,Company,Country\nRuleone,Thimphu Co,bhutanp4\nRuletwo,Paro Co,Nepal\n";
        var page = await client.GetAsync("/Imports/New");
        var form = new MultipartFormDataContent
        {
            { new StringContent(Token(await page.Content.ReadAsStringAsync())), "__RequestVerificationToken" },
            { new StringContent("Lead"), "target" },
        };
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", "rules.csv");
        var upload = await client.PostAsync("/Imports/Upload", form);
        Assert.Equal(HttpStatusCode.Redirect, upload.StatusCode);
        var jobId = IdFrom(upload);

        Assert.Contains("Assign new leads using the assignment rules", await client.GetStringAsync($"/Imports/Map/{jobId}"));
        await PostAsync(client, $"/Imports/Map/{jobId}", $"/Imports/Map/{jobId}", new()
        {
            ["Target"] = "Lead", ["Fields[0]"] = "LastName", ["Fields[1]"] = "Company", ["Fields[2]"] = "Country",
            ["DuplicateHandling"] = "Skip", ["OwnerId"] = admin, ["UseAssignmentRules"] = "true",
        });
        await PostAsync(client, $"/Imports/Preview/{jobId}", $"/Imports/Start/{jobId}", new());

        var job = await WithDbAsync(db => db.ImportJobs.SingleAsync(j => j.Id == jobId));
        Assert.Equal(2, job.CreatedCount);
        Assert.Equal(1, job.AssignedByRulesCount);
        Assert.Equal(1, job.EnrolledCount);
        Assert.True(await WithDbAsync(db => db.CadenceEnrollments.AnyAsync(e => e.CadenceId == cadenceId && e.Lead!.LastName == "Ruleone")));
        Assert.Contains("Assigned by rules", await client.GetStringAsync($"/Imports/Status/{jobId}"));
    }
}
