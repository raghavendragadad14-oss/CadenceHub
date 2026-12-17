using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Cadences;

namespace CadenceHub.Tests;

public class CadenceEngineTests
{
    [Fact]
    public async Task Enroll_creates_enrollment_first_task_and_timeline_entry()
    {
        using var t = new TestDb();
        var lead = t.AddLead();
        var cadence = t.AddCadence(CadenceStatus.Active, (StepType.Email, 0), (StepType.Call, 2));

        var result = await t.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(lead.Id)], t.UserId);

        Assert.Equal(new EnrollResult(1, 0, 0), result);
        var enrollment = t.Db.CadenceEnrollments.Single();
        Assert.Equal(EnrollmentStatus.Active, enrollment.Status);
        Assert.Equal(1, enrollment.CurrentStepOrder);
        var task = t.OpenTask(enrollment.Id);
        Assert.Equal(StepType.Email, task.Type);
        Assert.Equal(TestDb.Monday, task.DueAtUtc);
        Assert.Contains(t.Db.Activities, a => a.LeadId == lead.Id && a.Type == ActivityType.Cadence);
    }

    [Fact]
    public async Task Enroll_skips_prospects_already_in_a_cadence()
    {
        using var t = new TestDb();
        var lead = t.AddLead();
        var first = t.AddCadence(CadenceStatus.Active, (StepType.Email, 0));
        var second = t.AddCadence(CadenceStatus.Active, (StepType.Call, 0));
        await t.Engine.EnrollAsync(first.Id, [ProspectRef.ForLead(lead.Id)], t.UserId);

        var result = await t.Engine.EnrollAsync(second.Id, [ProspectRef.ForLead(lead.Id), ProspectRef.ForLead(Guid.NewGuid())], t.UserId);

        Assert.Equal(new EnrollResult(0, 1, 1), result);
        Assert.Single(t.Db.CadenceEnrollments);
    }

    [Theory]
    [InlineData(CadenceStatus.Draft)]
    [InlineData(CadenceStatus.Paused)]
    [InlineData(CadenceStatus.Archived)]
    public async Task Enroll_requires_an_active_cadence(CadenceStatus status)
    {
        using var t = new TestDb();
        var lead = t.AddLead();
        var cadence = t.AddCadence(status, (StepType.Email, 0));

        await Assert.ThrowsAsync<BusinessRuleException>(() => t.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(lead.Id)], t.UserId));
    }

    [Fact]
    public async Task Enroll_requires_steps()
    {
        using var t = new TestDb();
        var lead = t.AddLead();
        var cadence = t.AddCadence(CadenceStatus.Active);

        await Assert.ThrowsAsync<BusinessRuleException>(() => t.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(lead.Id)], t.UserId));
    }

    [Fact]
    public async Task Completing_a_step_opens_the_next_one_after_its_business_day_delay()
    {
        using var t = new TestDb();
        var lead = t.AddLead();
        var cadence = t.AddCadence(CadenceStatus.Active, (StepType.Call, 0), (StepType.Email, 5));
        await t.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(lead.Id)], t.UserId);
        var enrollment = t.Db.CadenceEnrollments.Single();
        var first = t.OpenTask(enrollment.Id);

        await t.Engine.CompleteTaskAsync(first.Id, StepOutcome.LeftVoicemail, "Call back Tuesday", null, t.UserId);

        Assert.Equal(StepTaskStatus.Completed, first.Status);
        Assert.Equal(StepOutcome.LeftVoicemail, first.Outcome);
        var next = t.OpenTask(enrollment.Id);
        Assert.Equal(2, next.StepOrder);
        Assert.Equal(TestDb.Monday.AddDays(7), next.DueAtUtc); // 5 business days from Monday is the next Monday
        Assert.Equal(2, enrollment.CurrentStepOrder);
        Assert.Contains(t.Db.Activities, a => a.Type == ActivityType.Call && a.Outcome == StepOutcome.LeftVoicemail && a.Body == "Call back Tuesday");
    }

    [Fact]
    public async Task Finishing_the_last_step_completes_the_enrollment()
    {
        using var t = new TestDb();
        var lead = t.AddLead();
        var cadence = t.AddCadence(CadenceStatus.Active, (StepType.Email, 0));
        await t.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(lead.Id)], t.UserId);
        var enrollment = t.Db.CadenceEnrollments.Single();

        await t.Engine.CompleteTaskAsync(t.OpenTask(enrollment.Id).Id, StepOutcome.Sent, null,
            new StepContent("Hello", "Body"), t.UserId);

        Assert.Equal(EnrollmentStatus.Completed, enrollment.Status);
        Assert.NotNull(enrollment.EndedAtUtc);
        Assert.Contains(t.Db.Activities, a => a.Type == ActivityType.Email && a.Subject == "Hello");
        Assert.DoesNotContain(t.Db.StepTasks, x => x.Status == StepTaskStatus.Open);
    }

    [Fact]
    public async Task Skip_moves_on_without_logging_the_step_as_done()
    {
        using var t = new TestDb();
        var lead = t.AddLead();
        var cadence = t.AddCadence(CadenceStatus.Active, (StepType.LinkedIn, 0), (StepType.Task, 0));
        await t.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(lead.Id)], t.UserId);
        var enrollment = t.Db.CadenceEnrollments.Single();
        var first = t.OpenTask(enrollment.Id);

        await t.Engine.SkipTaskAsync(first.Id, t.UserId);

        Assert.Equal(StepTaskStatus.Skipped, first.Status);
        Assert.Equal(StepType.Task, t.OpenTask(enrollment.Id).Type);
    }

    [Fact]
    public async Task A_step_can_only_be_completed_once()
    {
        using var t = new TestDb();
        var lead = t.AddLead();
        var cadence = t.AddCadence(CadenceStatus.Active, (StepType.Task, 0), (StepType.Task, 0));
        await t.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(lead.Id)], t.UserId);
        var first = t.OpenTask(t.Db.CadenceEnrollments.Single().Id);
        await t.Engine.CompleteTaskAsync(first.Id, StepOutcome.Done, null, null, t.UserId);

        await Assert.ThrowsAsync<BusinessRuleException>(() => t.Engine.CompleteTaskAsync(first.Id, StepOutcome.Done, null, null, t.UserId));
    }

    [Fact]
    public async Task Wait_steps_finish_when_due_and_open_the_next_step()
    {
        using var t = new TestDb();
        var lead = t.AddLead();
        var cadence = t.AddCadence(CadenceStatus.Active, (StepType.Wait, 2), (StepType.Call, 0));
        await t.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(lead.Id)], t.UserId);
        var enrollment = t.Db.CadenceEnrollments.Single();

        Assert.Equal(0, await t.Engine.ProcessDueWaitsAsync()); // not due yet

        t.Clock.UtcNow = TestDb.Monday.AddDays(2); // Wednesday
        Assert.Equal(1, await t.Engine.ProcessDueWaitsAsync());
        Assert.Equal(StepType.Call, t.OpenTask(enrollment.Id).Type);
    }

    [Fact]
    public async Task Wait_steps_hold_while_the_prospect_or_cadence_is_paused()
    {
        using var t = new TestDb();
        var lead = t.AddLead();
        var cadence = t.AddCadence(CadenceStatus.Active, (StepType.Wait, 1), (StepType.Call, 0));
        await t.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(lead.Id)], t.UserId);
        var enrollment = t.Db.CadenceEnrollments.Single();
        t.Clock.UtcNow = TestDb.Monday.AddDays(3);

        await t.Engine.PauseAsync(enrollment.Id, t.UserId);
        Assert.Equal(0, await t.Engine.ProcessDueWaitsAsync());

        await t.Engine.ResumeAsync(enrollment.Id, t.UserId);
        cadence.Status = CadenceStatus.Paused;
        await t.Db.SaveChangesAsync();
        Assert.Equal(0, await t.Engine.ProcessDueWaitsAsync());

        cadence.Status = CadenceStatus.Active;
        await t.Db.SaveChangesAsync();
        Assert.Equal(1, await t.Engine.ProcessDueWaitsAsync());
    }

    [Fact]
    public async Task Remove_cancels_open_steps_and_frees_the_prospect()
    {
        using var t = new TestDb();
        var lead = t.AddLead();
        var cadence = t.AddCadence(CadenceStatus.Active, (StepType.Email, 0));
        await t.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(lead.Id)], t.UserId);
        var enrollment = t.Db.CadenceEnrollments.Single();

        await t.Engine.RemoveAsync(enrollment.Id, "Not interested", t.UserId);

        Assert.Equal(EnrollmentStatus.Removed, enrollment.Status);
        Assert.Equal("Not interested", enrollment.EndReason);
        Assert.All(t.Db.StepTasks, x => Assert.Equal(StepTaskStatus.Cancelled, x.Status));
        var again = await t.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(lead.Id)], t.UserId);
        Assert.Equal(1, again.Enrolled);
    }

    [Fact]
    public async Task Pause_and_resume_check_the_current_status()
    {
        using var t = new TestDb();
        var lead = t.AddLead();
        var cadence = t.AddCadence(CadenceStatus.Active, (StepType.Email, 0));
        await t.Engine.EnrollAsync(cadence.Id, [ProspectRef.ForLead(lead.Id)], t.UserId);
        var id = t.Db.CadenceEnrollments.Single().Id;

        await Assert.ThrowsAsync<BusinessRuleException>(() => t.Engine.ResumeAsync(id, t.UserId));
        await t.Engine.PauseAsync(id, t.UserId);
        await Assert.ThrowsAsync<BusinessRuleException>(() => t.Engine.PauseAsync(id, t.UserId));
    }
}
