using System.Net;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Cadences;
using CadenceHub.Infrastructure.Reports;

namespace CadenceHub.Tests;

public class ReportServiceTests
{
    private static readonly TimeZoneInfo India = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

    // Monday 14 Dec 2026 is "today"; the report covers 8–14 Dec in India time.
    private static ReportFilter Week(Guid? user = null) => new(new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 14), India, user);

    private static void Email(TestDb t, DateTime sentUtc, Guid user, bool replied = false, bool bounced = false, Guid? enrollmentId = null, Guid? taskId = null) =>
        t.Db.EmailMessages.Add(new EmailMessage
        {
            Direction = EmailDirection.Outbound, UserId = user, MailboxId = Guid.NewGuid(), SentAtUtc = sentUtc,
            Status = bounced ? EmailStatus.Bounced : replied ? EmailStatus.Replied : EmailStatus.Sent,
            RepliedAtUtc = replied ? sentUtc.AddHours(3) : null, EnrollmentId = enrollmentId, StepTaskId = taskId,
            FromAddress = "rep@x.example", ToAddress = "p@y.example", Subject = "Hi",
        });

    private static void Act(TestDb t, ActivityType type, DateTime atUtc, Guid user, StepOutcome outcome = StepOutcome.None, Guid? enrollmentId = null) =>
        t.Db.Activities.Add(new Activity { Type = type, OccurredAtUtc = atUtc, OwnerId = user, Outcome = outcome, Subject = type.ToString(), EnrollmentId = enrollmentId });

    [Fact]
    public async Task Overview_counts_activity_in_the_period_by_local_day()
    {
        using var t = new TestDb();
        var me = t.UserId;
        var other = Guid.NewGuid();
        var mon = new DateTime(2026, 12, 14, 6, 0, 0, DateTimeKind.Utc);

        Email(t, mon, me, replied: true);
        Email(t, mon, me);
        Email(t, mon, me, bounced: true);
        Email(t, mon.AddDays(-30), me); // before the period
        Act(t, ActivityType.Call, mon, me, StepOutcome.Connected);
        Act(t, ActivityType.Call, mon, other, StepOutcome.NoAnswer);
        Act(t, ActivityType.LinkedIn, mon, me);
        Act(t, ActivityType.Event, mon, me);
        // 20:00 UTC on Sunday 13 Dec is 01:30 Monday in India.
        Act(t, ActivityType.Task, new DateTime(2026, 12, 13, 20, 0, 0, DateTimeKind.Utc), me);
        // A call to an unknown number has no timeline entry but still counts.
        t.Db.PhoneCalls.Add(new PhoneCall { UserId = me, StartedAtUtc = mon, Status = CallStatus.Completed, DurationSeconds = 90, Outcome = StepOutcome.Connected });
        t.Db.SaveChanges();

        var report = await new ReportService(t.Db, t.Clock).OverviewAsync(Week());

        var x = report.Totals;
        Assert.Equal(3, x.EmailsSent);
        Assert.Equal(1, x.EmailsReplied);
        Assert.Equal(1, x.EmailsBounced);
        Assert.Equal(3, x.Calls);
        Assert.Equal(2, x.CallsConnected);
        Assert.Equal(90, x.TalkSeconds);
        Assert.Equal(1, x.LinkedIn);
        Assert.Equal(1, x.Meetings);
        Assert.Equal(7, report.Daily.Count);
        var monday = report.Daily.Single(d => d.Date == new DateOnly(2026, 12, 14));
        Assert.Equal((3, 3, 1, 1), (monday.Emails, monday.Calls, monday.LinkedIn, monday.Tasks));
        Assert.Equal(8, report.Daily.Sum(d => d.Total));

        var mine = report.Reps.Single(r => r.UserId == me).Totals;
        Assert.Equal(2, mine.Calls);
        Assert.Equal(1, report.Reps.Single(r => r.UserId == other).Totals.Calls);

        var onlyOther = await new ReportService(t.Db, t.Clock).OverviewAsync(Week(other));
        Assert.Equal(0, onlyOther.Totals.EmailsSent);
        Assert.Equal(1, onlyOther.Totals.Calls);
    }

    [Fact]
    public async Task Steps_and_overdue_are_counted_per_rep_and_waits_are_left_out()
    {
        using var t = new TestDb();
        var lead = t.AddLead();
        var second = t.AddLead("Rao");
        var cadence = t.AddCadence(CadenceStatus.Active, (StepType.Call, 0), (StepType.Wait, 1), (StepType.Email, 0));
        await t.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(lead.Id), ProspectRef.ForLead(second.Id)], t.UserId);
        var tasks = t.Db.StepTasks.ToList();
        await t.Engine.CompleteTaskAsync(tasks[0].Id, StepOutcome.Connected, null, null, t.UserId);
        await t.Engine.SkipTaskAsync(tasks[1].Id, t.UserId);
        t.Clock.UtcNow = TestDb.Monday.AddDays(5); // the wait steps are now overdue, but waits don't count

        var report = await new ReportService(t.Db, t.Clock).OverviewAsync(
            new ReportFilter(new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 19), India, null));

        Assert.Equal(1, report.Totals.StepsCompleted);
        Assert.Equal(1, report.Totals.StepsSkipped);
        Assert.Equal(0, report.OverdueSteps);
    }

    [Fact]
    public async Task Cadence_reports_show_joins_finishes_replies_and_step_results()
    {
        using var t = new TestDb();
        var a = t.AddLead("A");
        var b = t.AddLead("B");
        var cadence = t.AddCadence(CadenceStatus.Active, (StepType.Email, 0), (StepType.Call, 0));
        await t.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(a.Id), ProspectRef.ForLead(b.Id)], t.UserId);
        foreach (var task in t.Db.StepTasks.ToList())
        {
            Email(t, TestDb.Monday, t.UserId, replied: task.EnrollmentId == t.Db.CadenceEnrollments.First(e => e.LeadId == a.Id).Id,
                enrollmentId: task.EnrollmentId, taskId: task.Id);
            await t.Engine.CompleteTaskAsync(task.Id, StepOutcome.Sent, null, null, t.UserId);
        }

        var calls = t.Db.StepTasks.Where(x => x.Type == StepType.Call).ToList();
        await t.Engine.CompleteTaskAsync(calls[0].Id, StepOutcome.Connected, null, null, t.UserId);
        await t.Engine.CompleteTaskAsync(calls[1].Id, StepOutcome.NoAnswer, null, null, t.UserId);

        var service = new ReportService(t.Db, t.Clock);
        var row = (await service.CadencesAsync(Week())).Single();
        Assert.Equal(2, row.Added);
        Assert.Equal(2, row.Finished);
        Assert.Equal(0, row.InCadenceNow);
        Assert.Equal(2, row.Totals.EmailsSent);
        Assert.Equal(0.5, row.Totals.ReplyRate);
        Assert.Equal(2, row.Totals.Calls);
        Assert.Equal(0.5, row.Totals.ConnectRate);

        var steps = await service.CadenceStepsAsync(cadence.Id, Week());
        Assert.Equal(2, steps[0].EmailsSent);
        Assert.Equal(1, steps[0].EmailsReplied);
        Assert.Equal(1, steps[1].Outcomes[StepOutcome.Connected]);
        Assert.Equal(1, steps[1].Outcomes[StepOutcome.NoAnswer]);
    }
}

/// <summary>The report pages and CSV downloads.</summary>
public partial class Phase1FlowTests
{
    [Fact]
    public async Task Report_pages_and_csv_downloads_work()
    {
        var client = await SignedInClientAsync();

        var overview = await client.GetStringAsync("/reports?range=7d");
        Assert.Contains("Activities per day", overview);
        Assert.Contains("By rep", overview);
        Assert.Contains("Last 7 days", overview);
        Assert.Contains("Cadence performance", await client.GetStringAsync("/reports/Cadences?range=90d"));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/reports?range=custom&from=2026-11-01&to=2026-11-30")).StatusCode);

        var csv = await client.GetAsync("/reports/Export?table=reps&range=30d");
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("Rep,Emails sent", (await csv.Content.ReadAsStringAsync()).TrimStart('﻿'));
        var daily = await (await client.GetAsync("/reports/Export?table=daily&range=7d")).Content.ReadAsStringAsync();
        Assert.Equal(8, daily.Trim().Split('\n').Length); // header + 7 days
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/reports/Export?table=nope")).StatusCode);
    }
}
