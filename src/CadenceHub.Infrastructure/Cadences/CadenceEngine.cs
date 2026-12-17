using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CadenceHub.Infrastructure.Cadences;

/// <summary>A lead or a contact to add to a cadence.</summary>
public readonly record struct ProspectRef(Guid? LeadId, Guid? ContactId)
{
    public static ProspectRef ForLead(Guid id) => new(id, null);
    public static ProspectRef ForContact(Guid id) => new(null, id);
}

public record EnrollResult(int Enrolled, int AlreadyInCadence, int NotFound);

/// <summary>Content recorded on the timeline when a step is completed (e.g. the email that was sent).</summary>
public record StepContent(string? Subject, string? Body);

/// <summary>
/// Moves prospects through cadences: adds them, creates the next due step when one is
/// finished, completes waits, and handles pause, resume and remove.
/// A prospect can be in only one active or paused cadence at a time.
/// </summary>
public class CadenceEngine(AppDbContext db, IClock clock, ILogger<CadenceEngine> logger)
{
    public async Task<EnrollResult> EnrollAsync(
        Guid cadenceId, IReadOnlyCollection<ProspectRef> prospects, Guid assignedToId, CancellationToken ct = default)
    {
        var cadence = await db.Cadences.Include(c => c.Steps)
            .FirstOrDefaultAsync(c => c.Id == cadenceId, ct)
            ?? throw new BusinessRuleException("That cadence no longer exists.");

        if (cadence.Status != CadenceStatus.Active)
        {
            throw new BusinessRuleException($"\"{cadence.Name}\" isn't active. Activate it before adding prospects.");
        }

        var firstStep = cadence.Steps.OrderBy(s => s.Order).FirstOrDefault()
            ?? throw new BusinessRuleException($"\"{cadence.Name}\" has no steps yet.");

        var leadIds = prospects.Where(p => p.LeadId.HasValue).Select(p => p.LeadId!.Value).Distinct().ToList();
        var contactIds = prospects.Where(p => p.ContactId.HasValue).Select(p => p.ContactId!.Value).Distinct().ToList();

        var leads = await db.Leads.Where(l => leadIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        var contacts = await db.Contacts.Where(c => contactIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);

        var busyLeads = await db.CadenceEnrollments
            .Where(e => e.LeadId != null && leadIds.Contains(e.LeadId.Value)
                        && (e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused))
            .Select(e => e.LeadId!.Value).ToListAsync(ct);
        var busyContacts = await db.CadenceEnrollments
            .Where(e => e.ContactId != null && contactIds.Contains(e.ContactId.Value)
                        && (e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused))
            .Select(e => e.ContactId!.Value).ToListAsync(ct);
        var busy = busyLeads.Concat(busyContacts).ToHashSet();

        int enrolled = 0, already = 0, missing = 0;
        var now = clock.UtcNow;

        foreach (var id in leadIds.Concat(contactIds))
        {
            ProspectBase? prospect = leads.TryGetValue(id, out var lead) ? lead
                : contacts.TryGetValue(id, out var contact) ? contact : null;

            if (prospect is null) { missing++; continue; }
            if (busy.Contains(id)) { already++; continue; }

            var enrollment = new CadenceEnrollment
            {
                CadenceId = cadence.Id,
                LeadId = prospect is Lead ? id : null,
                ContactId = prospect is Contact ? id : null,
                AssignedToId = assignedToId,
                Status = EnrollmentStatus.Active,
                EnrolledAtUtc = now,
            };
            db.CadenceEnrollments.Add(enrollment);
            AddTimeline(enrollment, prospect, ActivityType.Cadence, $"Added to cadence \"{cadence.Name}\"", assignedToId);
            OpenTask(enrollment, firstStep, now);
            enrolled++;
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Enrolled {Count} prospects in cadence {CadenceId}", enrolled, cadenceId);
        return new EnrollResult(enrolled, already, missing);
    }

    public async Task CompleteTaskAsync(
        Guid taskId, StepOutcome outcome, string? notes, StepContent? content, Guid userId, CancellationToken ct = default,
        Guid? phoneCallId = null)
    {
        var task = await LoadOpenTaskAsync(taskId, ct);
        var now = clock.UtcNow;

        task.Status = StepTaskStatus.Completed;
        task.CompletedAtUtc = now;
        task.Outcome = outcome;
        task.Notes = notes;

        var prospect = task.Enrollment!.Prospect!;
        var step = task.Step!;
        var subject = content?.Subject is { Length: > 0 } s ? s : DescribeStep(step, outcome);
        AddTimeline(task.Enrollment, prospect, ToActivityType(step.Type), subject, userId,
            body: content?.Body is { Length: > 0 } b ? AppendNotes(b, notes) : notes,
            outcome: outcome, taskId: task.Id, phoneCallId: phoneCallId);

        await AdvanceAsync(task.Enrollment, task.StepOrder, now, ct, step, outcome);
        await db.SaveChangesAsync(ct);
    }

    public async Task SkipTaskAsync(Guid taskId, Guid userId, CancellationToken ct = default)
    {
        var task = await LoadOpenTaskAsync(taskId, ct);
        var now = clock.UtcNow;

        task.Status = StepTaskStatus.Skipped;
        task.CompletedAtUtc = now;
        AddTimeline(task.Enrollment!, task.Enrollment!.Prospect!, ActivityType.Cadence,
            $"Skipped step {task.StepOrder}: {task.Step!.Name}", userId, taskId: task.Id);

        await AdvanceAsync(task.Enrollment, task.StepOrder, now, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task PauseAsync(Guid enrollmentId, Guid userId, CancellationToken ct = default)
    {
        var enrollment = await LoadEnrollmentAsync(enrollmentId, ct);
        if (enrollment.Status != EnrollmentStatus.Active)
        {
            throw new BusinessRuleException("Only an active cadence can be paused.");
        }

        enrollment.Status = EnrollmentStatus.Paused;
        AddTimeline(enrollment, enrollment.Prospect!, ActivityType.Cadence, $"Paused in \"{enrollment.Cadence!.Name}\"", userId);
        await db.SaveChangesAsync(ct);
    }

    public async Task ResumeAsync(Guid enrollmentId, Guid userId, CancellationToken ct = default)
    {
        var enrollment = await LoadEnrollmentAsync(enrollmentId, ct);
        if (enrollment.Status != EnrollmentStatus.Paused)
        {
            throw new BusinessRuleException("Only a paused cadence can be resumed.");
        }

        enrollment.Status = EnrollmentStatus.Active;
        AddTimeline(enrollment, enrollment.Prospect!, ActivityType.Cadence, $"Resumed in \"{enrollment.Cadence!.Name}\"", userId);
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveAsync(Guid enrollmentId, string reason, Guid userId, CancellationToken ct = default)
    {
        var enrollment = await LoadEnrollmentAsync(enrollmentId, ct);
        if (enrollment.Status is EnrollmentStatus.Completed or EnrollmentStatus.Removed)
        {
            throw new BusinessRuleException("This prospect is no longer in the cadence.");
        }

        var now = clock.UtcNow;
        enrollment.Status = EnrollmentStatus.Removed;
        enrollment.EndedAtUtc = now;
        enrollment.EndReason = reason;
        foreach (var open in await db.StepTasks.Where(t => t.EnrollmentId == enrollmentId && t.Status == StepTaskStatus.Open).ToListAsync(ct))
        {
            open.Status = StepTaskStatus.Cancelled;
            open.CompletedAtUtc = now;
        }

        AddTimeline(enrollment, enrollment.Prospect!, ActivityType.Cadence,
            $"Removed from \"{enrollment.Cadence!.Name}\" ({reason})", userId);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Ends an active or paused enrollment early because the prospect responded (for example replied
    /// to an email). It counts as completed, with the reason recorded, and open steps are cancelled.
    /// Returns false when the enrollment had already ended.
    /// </summary>
    public async Task<bool> EndEarlyAsync(Guid enrollmentId, string reason, Guid userId, CancellationToken ct = default)
    {
        var enrollment = await LoadEnrollmentAsync(enrollmentId, ct);
        if (enrollment.Status is not (EnrollmentStatus.Active or EnrollmentStatus.Paused))
        {
            return false;
        }

        var now = clock.UtcNow;
        enrollment.Status = EnrollmentStatus.Completed;
        enrollment.EndedAtUtc = now;
        enrollment.EndReason = reason;
        foreach (var open in await db.StepTasks.Where(t => t.EnrollmentId == enrollmentId && t.Status == StepTaskStatus.Open).ToListAsync(ct))
        {
            open.Status = StepTaskStatus.Cancelled;
            open.CompletedAtUtc = now;
        }

        AddTimeline(enrollment, enrollment.Prospect!, ActivityType.Cadence,
            $"Left \"{enrollment.Cadence!.Name}\" ({reason})", userId);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Completes wait steps whose time is up and creates the next step. Run by a background job.</summary>
    public async Task<int> ProcessDueWaitsAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var dueWaitIds = await db.StepTasks
            .Where(t => t.Type == StepType.Wait && t.Status == StepTaskStatus.Open && t.DueAtUtc <= now
                        && t.Enrollment!.Status == EnrollmentStatus.Active
                        && t.Enrollment.Cadence!.Status == CadenceStatus.Active)
            .OrderBy(t => t.DueAtUtc)
            .Select(t => t.Id)
            .Take(500)
            .ToListAsync(ct);

        foreach (var id in dueWaitIds)
        {
            var task = await LoadOpenTaskAsync(id, ct);
            task.Status = StepTaskStatus.Completed;
            task.CompletedAtUtc = now;
            await AdvanceAsync(task.Enrollment!, task.StepOrder, now, ct);
            await db.SaveChangesAsync(ct);
        }

        if (dueWaitIds.Count > 0)
        {
            logger.LogInformation("Completed {Count} wait steps", dueWaitIds.Count);
        }

        return dueWaitIds.Count;
    }

    /// <summary>
    /// Opens the next step. A branch on the finished step's outcome can jump to a later step
    /// or end the cadence; otherwise the next step in order follows.
    /// </summary>
    private async Task AdvanceAsync(
        CadenceEnrollment enrollment, int finishedOrder, DateTime now, CancellationToken ct,
        CadenceStep? finished = null, StepOutcome outcome = StepOutcome.None)
    {
        if (finished is not null && outcome != StepOutcome.None)
        {
            var branch = await db.StepBranches.AsNoTracking()
                .FirstOrDefaultAsync(b => b.CadenceStepId == finished.Id && b.Outcome == outcome, ct);
            if (branch?.Action == BranchAction.EndCadence)
            {
                await FinishAsync(enrollment, now, $"Branch: {Describe(outcome)}", $" ({Describe(outcome)})", ct);
                return;
            }

            if (branch is { Action: BranchAction.GoToStep, TargetStepId: { } targetId })
            {
                var target = await db.CadenceSteps.FirstOrDefaultAsync(
                    s => s.Id == targetId && s.CadenceId == enrollment.CadenceId && s.Order > finishedOrder, ct);
                if (target is not null)
                {
                    AddTimeline(enrollment, enrollment.Prospect!, ActivityType.Cadence,
                        $"Went to step {target.Order}: {target.Name} ({Describe(outcome)})", enrollment.AssignedToId);
                    OpenTask(enrollment, target, now);
                    return;
                }
            }
        }

        var next = await db.CadenceSteps
            .Where(s => s.CadenceId == enrollment.CadenceId && s.Order > finishedOrder)
            .OrderBy(s => s.Order)
            .FirstOrDefaultAsync(ct);

        if (next is null)
        {
            await FinishAsync(enrollment, now, "Finished all steps", "", ct);
            return;
        }

        OpenTask(enrollment, next, now);
    }

    private async Task FinishAsync(CadenceEnrollment enrollment, DateTime now, string reason, string suffix, CancellationToken ct)
    {
        enrollment.Status = EnrollmentStatus.Completed;
        enrollment.EndedAtUtc = now;
        enrollment.EndReason = reason;
        var cadenceName = enrollment.Cadence?.Name
            ?? await db.Cadences.Where(c => c.Id == enrollment.CadenceId).Select(c => c.Name).FirstAsync(ct);
        AddTimeline(enrollment, enrollment.Prospect!, ActivityType.Cadence,
            $"Completed cadence \"{cadenceName}\"{suffix}", enrollment.AssignedToId);
    }

    private void OpenTask(CadenceEnrollment enrollment, CadenceStep step, DateTime now)
    {
        enrollment.CurrentStepOrder = step.Order;
        db.StepTasks.Add(new StepTask
        {
            Enrollment = enrollment,
            EnrollmentId = enrollment.Id,
            CadenceStepId = step.Id,
            StepOrder = step.Order,
            Type = step.Type,
            AssignedToId = enrollment.AssignedToId,
            DueAtUtc = BusinessDays.Add(now, step.DelayDays),
            Status = StepTaskStatus.Open,
        });
    }

    private async Task<StepTask> LoadOpenTaskAsync(Guid taskId, CancellationToken ct)
    {
        var task = await db.StepTasks
            .Include(t => t.Step)
            .Include(t => t.Enrollment!).ThenInclude(e => e.Lead)
            .Include(t => t.Enrollment!).ThenInclude(e => e.Contact)
            .Include(t => t.Enrollment!).ThenInclude(e => e.Cadence)
            .FirstOrDefaultAsync(t => t.Id == taskId, ct)
            ?? throw new BusinessRuleException("That step no longer exists.");

        if (task.Status != StepTaskStatus.Open)
        {
            throw new BusinessRuleException("This step has already been done.");
        }

        if (task.Enrollment!.Status != EnrollmentStatus.Active)
        {
            throw new BusinessRuleException("This prospect's cadence is paused or has ended.");
        }

        return task;
    }

    private async Task<CadenceEnrollment> LoadEnrollmentAsync(Guid enrollmentId, CancellationToken ct) =>
        await db.CadenceEnrollments
            .Include(e => e.Lead).Include(e => e.Contact).Include(e => e.Cadence)
            .FirstOrDefaultAsync(e => e.Id == enrollmentId, ct)
        ?? throw new BusinessRuleException("That cadence membership no longer exists.");

    private void AddTimeline(
        CadenceEnrollment enrollment, ProspectBase prospect, ActivityType type, string subject, Guid ownerId,
        string? body = null, StepOutcome outcome = StepOutcome.None, Guid? taskId = null, Guid? phoneCallId = null)
    {
        db.Activities.Add(new Activity
        {
            Type = type,
            Status = ActivityStatus.Completed,
            Subject = subject.Length > 300 ? subject[..300] : subject,
            Body = body,
            Outcome = outcome,
            OccurredAtUtc = clock.UtcNow,
            LeadId = prospect is Lead ? prospect.Id : null,
            ContactId = prospect is Contact ? prospect.Id : null,
            AccountId = (prospect as Contact)?.AccountId,
            EnrollmentId = enrollment.Id,
            StepTaskId = taskId,
            PhoneCallId = phoneCallId,
            OwnerId = ownerId,
        });
    }

    private static ActivityType ToActivityType(StepType type) => type switch
    {
        StepType.Email => ActivityType.Email,
        StepType.Call => ActivityType.Call,
        StepType.LinkedIn => ActivityType.LinkedIn,
        _ => ActivityType.Task,
    };

    private static string DescribeStep(CadenceStep step, StepOutcome outcome) => step.Type switch
    {
        StepType.Call => $"Call · {Describe(outcome)}",
        StepType.LinkedIn => $"LinkedIn · {step.Name} · {Describe(outcome)}",
        StepType.Email => $"Email · {step.Name}",
        _ => $"Task · {step.Name}",
    };

    public static string Describe(StepOutcome outcome) => outcome switch
    {
        StepOutcome.Connected => "Connected",
        StepOutcome.LeftVoicemail => "Left voicemail",
        StepOutcome.NoAnswer => "No answer",
        StepOutcome.WrongNumber => "Wrong number",
        StepOutcome.Sent => "Sent",
        StepOutcome.Done => "Done",
        StepOutcome.AlreadyConnected => "Already connected",
        StepOutcome.NotOnLinkedIn => "Not on LinkedIn",
        _ => "Done",
    };

    private static string AppendNotes(string body, string? notes) =>
        string.IsNullOrWhiteSpace(notes) ? body : $"{body}\n\nNotes: {notes}";
}
