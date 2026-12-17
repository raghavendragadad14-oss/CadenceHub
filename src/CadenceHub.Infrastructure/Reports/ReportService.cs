using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Infrastructure.Reports;

/// <summary>
/// What a report covers: local calendar days <paramref name="FromDate"/> to <paramref name="ToDate"/>
/// (inclusive) in <paramref name="TimeZone"/>, for one rep or everyone (<paramref name="UserId"/> null).
/// </summary>
public record ReportFilter(DateOnly FromDate, DateOnly ToDate, TimeZoneInfo TimeZone, Guid? UserId)
{
    public DateTime FromUtc => TimeZoneInfo.ConvertTimeToUtc(FromDate.ToDateTime(TimeOnly.MinValue), TimeZone);
    public DateTime ToUtc => TimeZoneInfo.ConvertTimeToUtc(ToDate.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeZone);
    public int Days => ToDate.DayNumber - FromDate.DayNumber + 1;
}

/// <summary>Counts for one rep, one cadence or the whole team.</summary>
public class ActivityTotals
{
    public int EmailsSent { get; set; }
    public int EmailsReplied { get; set; }
    public int EmailsBounced { get; set; }
    public int Calls { get; set; }
    public int CallsConnected { get; set; }
    public int TalkSeconds { get; set; }
    public int LinkedIn { get; set; }
    public int Tasks { get; set; }
    public int Meetings { get; set; }
    public int StepsCompleted { get; set; }
    public int StepsSkipped { get; set; }

    public double? ReplyRate => EmailsSent == 0 ? null : (double)EmailsReplied / EmailsSent;
    public double? ConnectRate => Calls == 0 ? null : (double)CallsConnected / Calls;
    public int Touches => EmailsSent + Calls + LinkedIn + Tasks;
}

public record DailyActivity(DateOnly Date, int Emails, int Calls, int LinkedIn, int Tasks)
{
    public int Total => Emails + Calls + LinkedIn + Tasks;
}

public record RepReport(Guid UserId, ActivityTotals Totals, int OverdueSteps);

public record CadenceReport(
    Guid CadenceId, string Name, CadenceStatus Status,
    int Added, int InCadenceNow, int Finished, int Removed, ActivityTotals Totals);

public record StepReport(
    int Order, StepType Type, string Name, int Completed, int Skipped,
    IReadOnlyDictionary<StepOutcome, int> Outcomes, int EmailsSent, int EmailsReplied, int BranchCount)
{
    public double? ReplyRate => EmailsSent == 0 ? null : (double)EmailsReplied / EmailsSent;
}

public record OverviewReport(ActivityTotals Totals, int OverdueSteps, IReadOnlyList<DailyActivity> Daily, IReadOnlyList<RepReport> Reps);

/// <summary>
/// Reporting queries. Emails count by when they were sent (a reply counts toward the email it answers);
/// calls, LinkedIn, tasks and meetings by when they were logged; steps by when they were done.
/// </summary>
public class ReportService(AppDbContext db, IClock clock)
{
    private sealed record Email(Guid UserId, Guid? EnrollmentId, Guid? StepTaskId, DateTime At, bool Replied, bool Bounced);
    private sealed record Act(Guid UserId, ActivityType Type, StepOutcome Outcome, Guid? EnrollmentId, DateTime At);
    private sealed record Call(Guid UserId, StepOutcome Outcome, Guid? StepTaskId, DateTime At, int Seconds, bool Linked);
    private sealed record Step(Guid UserId, Guid EnrollmentId, Guid StepId, StepType Type, StepTaskStatus Status, StepOutcome Outcome);

    public async Task<OverviewReport> OverviewAsync(ReportFilter f, CancellationToken ct = default)
    {
        var (emails, acts, calls, steps) = await LoadAsync(f, ct);
        var overdue = await OverdueAsync(f.UserId, ct);

        var totals = Totals(emails, acts, calls, steps);
        var daily = new List<DailyActivity>();
        for (var d = f.FromDate; d <= f.ToDate; d = d.AddDays(1))
        {
            var day = d;
            daily.Add(new DailyActivity(day,
                emails.Count(e => Local(e.At, f) == day),
                acts.Count(a => a.Type == ActivityType.Call && Local(a.At, f) == day) + calls.Count(c => !c.Linked && Local(c.At, f) == day),
                acts.Count(a => a.Type == ActivityType.LinkedIn && Local(a.At, f) == day),
                acts.Count(a => a.Type == ActivityType.Task && Local(a.At, f) == day)));
        }

        var userIds = emails.Select(e => e.UserId).Concat(acts.Select(a => a.UserId)).Concat(calls.Select(c => c.UserId))
            .Concat(steps.Select(s => s.UserId)).Concat(overdue.Keys).Distinct();
        var reps = userIds.Select(u => new RepReport(u,
                Totals(emails.Where(e => e.UserId == u), acts.Where(a => a.UserId == u), calls.Where(c => c.UserId == u), steps.Where(s => s.UserId == u)),
                overdue.GetValueOrDefault(u)))
            .OrderByDescending(r => r.Totals.Touches).ToList();

        return new OverviewReport(totals, overdue.Values.Sum(), daily, reps);
    }

    public async Task<List<CadenceReport>> CadencesAsync(ReportFilter f, CancellationToken ct = default)
    {
        var (emails, acts, calls, steps) = await LoadAsync(f, ct);
        var enrollments = await Scope(db.CadenceEnrollments.AsNoTracking(), f.UserId)
            .Select(e => new { e.Id, e.CadenceId, e.Status, e.EnrolledAtUtc, e.EndedAtUtc })
            .ToListAsync(ct);
        var cadenceOf = enrollments.ToDictionary(e => e.Id, e => e.CadenceId);
        var callTaskIds = calls.Where(c => c.StepTaskId != null).Select(c => c.StepTaskId!.Value).Distinct().ToList();
        var stepCadence = await db.CadenceSteps.AsNoTracking().Select(s => new { s.Id, s.CadenceId }).ToDictionaryAsync(s => s.Id, s => s.CadenceId, ct);
        var taskCadence = (await db.StepTasks.AsNoTracking()
                .Where(t => callTaskIds.Contains(t.Id))
                .Select(t => new { t.Id, t.CadenceStepId }).ToListAsync(ct))
            .ToDictionary(t => t.Id, t => stepCadence.GetValueOrDefault(t.CadenceStepId));

        Guid? Of(Guid? enrollmentId) => enrollmentId is { } id && cadenceOf.TryGetValue(id, out var c) ? c : null;

        var cadences = await db.Cadences.AsNoTracking().Where(c => c.Status != CadenceStatus.Draft || c.Enrollments.Any())
            .Select(c => new { c.Id, c.Name, c.Status }).ToListAsync(ct);

        return cadences.Select(c =>
            {
                var mine = enrollments.Where(e => e.CadenceId == c.Id).ToList();
                return new CadenceReport(c.Id, c.Name, c.Status,
                    Added: mine.Count(e => e.EnrolledAtUtc >= f.FromUtc && e.EnrolledAtUtc < f.ToUtc),
                    InCadenceNow: mine.Count(e => e.Status is EnrollmentStatus.Active or EnrollmentStatus.Paused),
                    Finished: mine.Count(e => e.Status == EnrollmentStatus.Completed && e.EndedAtUtc >= f.FromUtc && e.EndedAtUtc < f.ToUtc),
                    Removed: mine.Count(e => e.Status == EnrollmentStatus.Removed && e.EndedAtUtc >= f.FromUtc && e.EndedAtUtc < f.ToUtc),
                    Totals: Totals(
                        emails.Where(e => Of(e.EnrollmentId) == c.Id),
                        acts.Where(a => a.Type != ActivityType.Call && Of(a.EnrollmentId) == c.Id),
                        // Talk time from the cadence's step calls; call counts from the cadence's call activities.
                        calls.Where(x => x.StepTaskId is { } t && taskCadence.GetValueOrDefault(t) == c.Id),
                        steps.Where(s => Of(s.EnrollmentId) == c.Id),
                        callActs: acts.Where(a => a.Type == ActivityType.Call && Of(a.EnrollmentId) == c.Id)));
            })
            .OrderByDescending(r => r.InCadenceNow + r.Added).ThenBy(r => r.Name).ToList();
    }

    public async Task<List<StepReport>> CadenceStepsAsync(Guid cadenceId, ReportFilter f, CancellationToken ct = default)
    {
        var cadenceSteps = await db.CadenceSteps.AsNoTracking().Where(s => s.CadenceId == cadenceId).OrderBy(s => s.Order)
            .Select(s => new { s.Id, s.Order, s.Type, s.Name, Branches = s.Branches.Count }).ToListAsync(ct);
        var ids = cadenceSteps.Select(s => s.Id).ToList();

        var tasks = await Scope(db.StepTasks.AsNoTracking(), f.UserId)
            .Where(t => ids.Contains(t.CadenceStepId) && t.CompletedAtUtc >= f.FromUtc && t.CompletedAtUtc < f.ToUtc
                        && (t.Status == StepTaskStatus.Completed || t.Status == StepTaskStatus.Skipped))
            .Select(t => new { t.Id, t.CadenceStepId, t.Status, t.Outcome }).ToListAsync(ct);
        var taskIds = tasks.Select(t => t.Id).ToList();
        var taskStep = tasks.ToDictionary(t => t.Id, t => t.CadenceStepId);
        var mail = await db.EmailMessages.AsNoTracking()
            .Where(m => m.Direction == EmailDirection.Outbound && m.StepTaskId != null && taskIds.Contains(m.StepTaskId.Value)
                        && (m.Status == EmailStatus.Sent || m.Status == EmailStatus.Replied || m.Status == EmailStatus.Bounced))
            .Select(m => new { m.StepTaskId, Replied = m.RepliedAtUtc != null }).ToListAsync(ct);

        return cadenceSteps.Select(s =>
        {
            var mine = tasks.Where(t => t.CadenceStepId == s.Id).ToList();
            var sent = mail.Where(m => taskStep[m.StepTaskId!.Value] == s.Id).ToList();
            return new StepReport(s.Order, s.Type, s.Name,
                mine.Count(t => t.Status == StepTaskStatus.Completed),
                mine.Count(t => t.Status == StepTaskStatus.Skipped),
                mine.Where(t => t.Status == StepTaskStatus.Completed && t.Outcome != StepOutcome.None)
                    .GroupBy(t => t.Outcome).ToDictionary(g => g.Key, g => g.Count()),
                sent.Count, sent.Count(m => m.Replied), s.Branches);
        }).ToList();
    }

    // ---- loading ----

    private async Task<(List<Email>, List<Act>, List<Call>, List<Step>)> LoadAsync(ReportFilter f, CancellationToken ct)
    {
        var (from, to) = (f.FromUtc, f.ToUtc);

        var emailQuery = db.EmailMessages.AsNoTracking()
            .Where(m => m.Direction == EmailDirection.Outbound && m.SentAtUtc >= from && m.SentAtUtc < to
                        && (m.Status == EmailStatus.Sent || m.Status == EmailStatus.Replied || m.Status == EmailStatus.Bounced));
        if (f.UserId is { } eu) emailQuery = emailQuery.Where(m => m.UserId == eu);
        var emails = await emailQuery
            .Select(m => new Email(m.UserId, m.EnrollmentId, m.StepTaskId, m.SentAtUtc!.Value, m.RepliedAtUtc != null, m.Status == EmailStatus.Bounced))
            .ToListAsync(ct);

        var types = new[] { ActivityType.Call, ActivityType.LinkedIn, ActivityType.Task, ActivityType.Event };
        var actQuery = db.Activities.AsNoTracking()
            .Where(a => types.Contains(a.Type) && a.Status == ActivityStatus.Completed && a.OccurredAtUtc >= from && a.OccurredAtUtc < to);
        if (f.UserId is { } au) actQuery = actQuery.Where(a => a.OwnerId == au);
        var acts = await actQuery.Select(a => new Act(a.OwnerId, a.Type, a.Outcome, a.EnrollmentId, a.OccurredAtUtc)).ToListAsync(ct);

        // Every finished call for talk time; calls with no timeline entry (unknown numbers, not logged yet) also count as calls.
        var callQuery = db.PhoneCalls.AsNoTracking()
            .Where(c => c.StartedAtUtc >= from && c.StartedAtUtc < to && c.Status >= CallStatus.Completed);
        if (f.UserId is { } cu) callQuery = callQuery.Where(c => c.UserId == cu);
        var calls = await callQuery
            .Select(c => new Call(c.UserId, c.Outcome, c.StepTaskId, c.StartedAtUtc, c.DurationSeconds, c.ActivityId != null))
            .ToListAsync(ct);

        var steps = await Scope(db.StepTasks.AsNoTracking(), f.UserId)
            .Where(t => t.Type != StepType.Wait && t.CompletedAtUtc >= from && t.CompletedAtUtc < to
                        && (t.Status == StepTaskStatus.Completed || t.Status == StepTaskStatus.Skipped))
            .Select(t => new Step(t.AssignedToId, t.EnrollmentId, t.CadenceStepId, t.Type, t.Status, t.Outcome))
            .ToListAsync(ct);

        return (emails, acts, calls, steps);
    }

    private async Task<Dictionary<Guid, int>> OverdueAsync(Guid? userId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        return await Scope(db.StepTasks.AsNoTracking(), userId)
            .Where(t => t.Status == StepTaskStatus.Open && t.Type != StepType.Wait && t.DueAtUtc < now)
            .GroupBy(t => t.AssignedToId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, ct);
    }

    private static IQueryable<StepTask> Scope(IQueryable<StepTask> q, Guid? userId) =>
        userId is { } u ? q.Where(t => t.AssignedToId == u) : q;

    private static IQueryable<CadenceEnrollment> Scope(IQueryable<CadenceEnrollment> q, Guid? userId) =>
        userId is { } u ? q.Where(e => e.AssignedToId == u) : q;

    private static DateOnly Local(DateTime utc, ReportFilter f) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), f.TimeZone));

    private static ActivityTotals Totals(
        IEnumerable<Email> emails, IEnumerable<Act> acts, IEnumerable<Call> calls, IEnumerable<Step> steps,
        IEnumerable<Act>? callActs = null)
    {
        var e = emails.ToList();
        var a = acts.ToList();
        var c = calls.ToList();
        var s = steps.ToList();
        var loggedCalls = (callActs ?? a.Where(x => x.Type == ActivityType.Call)).ToList();
        var unlinked = callActs is null ? c.Where(x => !x.Linked).ToList() : [];
        return new ActivityTotals
        {
            EmailsSent = e.Count,
            EmailsReplied = e.Count(x => x.Replied),
            EmailsBounced = e.Count(x => x.Bounced),
            Calls = loggedCalls.Count + unlinked.Count,
            CallsConnected = loggedCalls.Count(x => x.Outcome == StepOutcome.Connected) + unlinked.Count(x => x.Outcome == StepOutcome.Connected),
            TalkSeconds = c.Sum(x => x.Seconds),
            LinkedIn = a.Count(x => x.Type == ActivityType.LinkedIn),
            Tasks = a.Count(x => x.Type == ActivityType.Task),
            Meetings = a.Count(x => x.Type == ActivityType.Event),
            StepsCompleted = s.Count(x => x.Status == StepTaskStatus.Completed),
            StepsSkipped = s.Count(x => x.Status == StepTaskStatus.Skipped),
        };
    }
}
