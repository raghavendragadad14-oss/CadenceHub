using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Entities;
using CadenceHub.Core.Security;
using CadenceHub.Core.Templates;
using CadenceHub.Infrastructure.Cadences;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Infrastructure.Calls;
using CadenceHub.Infrastructure.Email;
using CadenceHub.Web.Infrastructure;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

/// <summary>
/// The rep's list of due cadence steps, and the screen to work one step at a time.
/// "Today" means up to the end of today in the rep's own time zone.
/// </summary>
public class WorkQueueController(AppDbContext db, CadenceEngine engine, EmailService email, CallService calls, RecordPanels panels, IClock clock) : AppController
{
    private const int MaxRows = 500;

    public async Task<IActionResult> Index(string when = "today", StepType? type = null, Guid? cadence = null)
    {
        ViewData["ActiveNav"] = "work-queue";
        var nowUtc = clock.UtcNow;
        var nowLocal = User.ToLocal(nowUtc);
        var endOfTodayUtc = User.EndOfTodayUtc(nowUtc);
        var startOfTodayUtc = User.LocalToUtc(nowLocal.Date);

        var mine = MyOpenTasks();
        var overdue = await mine.CountAsync(t => t.DueAtUtc < startOfTodayUtc);
        var today = await mine.CountAsync(t => t.DueAtUtc <= endOfTodayUtc);
        var upcoming = await mine.CountAsync(t => t.DueAtUtc > endOfTodayUtc);

        var query = when == "upcoming" ? mine.Where(t => t.DueAtUtc > endOfTodayUtc) : mine.Where(t => t.DueAtUtc <= endOfTodayUtc);
        var typeCounts = await query.GroupBy(t => t.Type).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count);
        if (type is { } st) query = query.Where(t => t.Type == st);
        if (cadence is { } cid) query = query.Where(t => t.Enrollment!.CadenceId == cid);

        var rows = (await Project(query.OrderBy(t => t.Step!.Priority == StepPriority.High ? 0 : 1).ThenBy(t => t.DueAtUtc)).Take(MaxRows).ToListAsync())
            .Select(r => ToRow(r, nowLocal))
            .ToList();

        var cadences = await mine.Select(t => new { t.Enrollment!.CadenceId, t.Enrollment.Cadence!.Name }).Distinct()
            .OrderBy(c => c.Name)
            .Select(c => new SelectListItem(c.Name, c.CadenceId.ToString(), c.CadenceId == cadence))
            .ToListAsync();

        return View(new WorkQueueViewModel
        {
            When = when == "upcoming" ? "upcoming" : "today",
            Type = type,
            CadenceId = cadence,
            Rows = rows,
            OverdueCount = overdue,
            TodayCount = today,
            UpcomingCount = upcoming,
            TypeCounts = typeCounts,
            Cadences = cadences,
        });
    }

    public async Task<IActionResult> Step(Guid id)
    {
        var task = await db.StepTasks.AsNoTracking()
            .Include(t => t.Step!).ThenInclude(s => s.Template)
            .Include(t => t.Enrollment!).ThenInclude(e => e.Cadence!).ThenInclude(c => c.Steps)
            .Include(t => t.Enrollment!).ThenInclude(e => e.Lead)
            .Include(t => t.Enrollment!).ThenInclude(e => e.Contact!).ThenInclude(c => c.Account)
            .FirstOrDefaultAsync(t => t.Id == id);
        if (task is null) return NotFound();

        ViewData["ActiveNav"] = "work-queue";
        var enrollment = task.Enrollment!;
        var prospect = enrollment.Prospect!;
        var isLead = enrollment.LeadId != null;
        var company = enrollment.Lead?.Company ?? enrollment.Contact?.Account?.Name;
        var nowUtc = clock.UtcNow;
        var nowLocal = User.ToLocal(nowUtc);
        var dueLocal = User.ToLocal(task.DueAtUtc);

        var values = MergeFields.BuildValues(prospect, company, User.FirstName(), User.FindFirst(CadenceHub.Infrastructure.Identity.AppClaimsPrincipalFactory.FullNameClaim)?.Value ?? User.Identity?.Name ?? "", User.Identity?.Name,
            await email.BookingLinkAsync(UserId));
        var template = task.Step!.Template;
        var subject = template?.Subject is null ? null : MergeFields.Render(template.Subject, values);
        var body = template is null ? null : MergeFields.Render(template.Body, values);
        var unknown = template is null ? [] : MergeFields.FindUnknown(template.Subject, values).Concat(MergeFields.FindUnknown(template.Body, values)).Distinct().ToList();

        // Position in today's queue, for "3 of 12" and the next button.
        var endOfTodayUtc = User.EndOfTodayUtc(nowUtc);
        var queueIds = await MyOpenTasks().Where(t => t.DueAtUtc <= endOfTodayUtc)
            .OrderBy(t => t.Step!.Priority == StepPriority.High ? 0 : 1).ThenBy(t => t.DueAtUtc).Select(t => t.Id).Take(MaxRows).ToListAsync();
        var index = queueIds.IndexOf(id);
        var after = index >= 0 ? queueIds.Skip(index + 1) : queueIds.Where(q => q != id);
        Guid? next = after.Any() ? after.First() : null;

        string? blocked = task.Status != StepTaskStatus.Open ? "This step is already done."
            : enrollment.Status != EnrollmentStatus.Active ? "This prospect is paused in the cadence. Resume them to work this step."
            : enrollment.Cadence!.Status != CadenceStatus.Active ? "This cadence is paused or archived."
            : task.AssignedToId != UserId && !IsManager ? "This step belongs to another rep."
            : null;

        var url = $"/work-queue/Step/{id}";
        return View(new WorkStepViewModel
        {
            Task = task,
            Step = task.Step,
            Prospect = prospect,
            IsLead = isLead,
            Company = company,
            AccountId = enrollment.Contact?.AccountId,
            CadenceName = enrollment.Cadence!.Name,
            StepCount = enrollment.Cadence.Steps.Count,
            DueText = Ui.DueText(dueLocal, nowLocal),
            IsOverdue = dueLocal.Date < nowLocal.Date,
            Subject = subject,
            Body = body,
            UnknownFields = unknown,
            QueuePosition = index + 1,
            QueueTotal = queueIds.Count,
            NextTaskId = next,
            CanWork = blocked is null,
            Mailbox = await email.GetMailboxAsync(UserId),
            AutoSend = task.Step.AutoSend,
            CallBar = task.Type == StepType.Call && !prospect.DoNotCall
                ? new CallBarModel
                {
                    LeadId = isLead ? prospect.Id : null,
                    ContactId = isLead ? null : prospect.Id,
                    StepTaskId = blocked is null ? task.Id : null,
                    ProspectName = prospect.FullName,
                    Numbers = CallBarModel.NumbersOf(prospect),
                    Setup = await calls.GetSetupAsync(UserId),
                }
                : null,
            BlockedReason = blocked,
            Activity = await panels.ActivityAsync(User, url, null, isLead ? prospect.Id : null, isLead ? null : prospect.Id) is var a
                ? new ActivityPanelViewModel
                {
                    LeadId = a.LeadId, ContactId = a.ContactId, ReturnUrl = url, ShowQuickActions = false,
                    Upcoming = a.Upcoming.Where(u => u.Id != id).ToList(), PastByMonth = a.PastByMonth,
                }
                : null!,
        });
    }

    [HttpPost]
    public async Task<IActionResult> Complete(Guid id, StepOutcome outcome, string? notes, string? subject, string? body, Guid? next, Guid? callId)
    {
        if (!await CanWorkAsync(id)) return RedirectToAction(nameof(Step), new { id });

        // A call made from the call bar: logging it completes the step and links the call.
        if (callId is { } cid && await db.PhoneCalls.AnyAsync(c => c.Id == cid && c.StepTaskId == id && c.UserId == UserId && c.LoggedAtUtc == null))
        {
            if (await TryRunAsync(() => calls.LogAsync(cid, UserId, outcome, Trim(notes, 4000))))
            {
                Success("Call logged.");
                return GoNext(next);
            }

            return RedirectToAction(nameof(Step), new { id });
        }

        var content = subject is null && body is null ? null : new StepContent(Trim(subject, 300), Trim(body, 20000));
        if (await TryRunAsync(() => engine.CompleteTaskAsync(id, outcome == StepOutcome.None ? StepOutcome.Done : outcome, Trim(notes, 4000), content, UserId)))
        {
            Success("Step done.");
            return GoNext(next);
        }

        return RedirectToAction(nameof(Step), new { id });
    }

    /// <summary>Sends the email step from the rep's mailbox, then moves on like "Mark as sent".</summary>
    [HttpPost]
    public async Task<IActionResult> SendEmail(Guid id, string? subject, string? body, Guid? next)
    {
        if (!await CanWorkAsync(id)) return RedirectToAction(nameof(Step), new { id });

        var prospect = await db.StepTasks.AsNoTracking().Where(t => t.Id == id)
            .Select(t => new { t.Enrollment!.LeadId, t.Enrollment.ContactId }).FirstAsync();
        if (await TryRunAsync(() => email.SendToProspectAsync(new EmailSendRequest(UserId, prospect.LeadId, prospect.ContactId, subject ?? "", body ?? "", id))))
        {
            Success("Email sent.");
            return GoNext(next);
        }

        return RedirectToAction(nameof(Step), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Skip(Guid id, Guid? next)
    {
        if (!await CanWorkAsync(id)) return RedirectToAction(nameof(Step), new { id });

        if (await TryRunAsync(() => engine.SkipTaskAsync(id, UserId)))
        {
            Success("Step skipped.");
            return GoNext(next);
        }

        return RedirectToAction(nameof(Step), new { id });
    }

    private IActionResult GoNext(Guid? next) =>
        next is { } n ? RedirectToAction(nameof(Step), new { id = n }) : RedirectToAction(nameof(Index));

    private bool IsManager => User.IsInRole(Roles.Admin) || User.IsInRole(Roles.CadenceCreator);

    private async Task<bool> CanWorkAsync(Guid id)
    {
        var t = await db.StepTasks.AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new { x.AssignedToId, x.Type, Enrollment = x.Enrollment!.Status, Cadence = x.Enrollment.Cadence!.Status })
            .FirstOrDefaultAsync();
        string? problem = t is null ? "That step no longer exists."
            : t.Type == StepType.Wait ? "Wait steps finish on their own."
            : t.Enrollment != EnrollmentStatus.Active ? "This prospect is paused in the cadence."
            : t.Cadence != CadenceStatus.Active ? "This cadence is paused or archived."
            : t.AssignedToId != UserId && !IsManager ? "This step belongs to another rep."
            : null;
        if (problem is not null) Error(problem);
        return problem is null;
    }

    private IQueryable<StepTask> MyOpenTasks()
    {
        var me = UserId;
        return db.StepTasks.AsNoTracking().Where(t =>
            t.AssignedToId == me && t.Status == StepTaskStatus.Open && t.Type != StepType.Wait
            && t.Enrollment!.Status == EnrollmentStatus.Active && t.Enrollment.Cadence!.Status == CadenceStatus.Active);
    }

    private sealed record RawRow(
        Guid Id, StepType Type, int StepOrder, string StepName, StepPriority Priority, DateTime DueAtUtc,
        Guid? LeadId, Guid? ContactId, string? FirstName, string LastName, string? Title, string? Company,
        Guid CadenceId, string CadenceName);

    private static IQueryable<RawRow> Project(IQueryable<StepTask> q) => q.Select(t => new RawRow(
        t.Id, t.Type, t.StepOrder, t.Step!.Name, t.Step.Priority, t.DueAtUtc,
        t.Enrollment!.LeadId, t.Enrollment.ContactId,
        t.Enrollment.Lead != null ? t.Enrollment.Lead.FirstName : t.Enrollment.Contact!.FirstName,
        t.Enrollment.Lead != null ? t.Enrollment.Lead.LastName : t.Enrollment.Contact!.LastName,
        t.Enrollment.Lead != null ? t.Enrollment.Lead.Title : t.Enrollment.Contact!.Title,
        t.Enrollment.Lead != null ? t.Enrollment.Lead.Company : (t.Enrollment.Contact!.Account != null ? t.Enrollment.Contact.Account.Name : null),
        t.Enrollment.CadenceId, t.Enrollment.Cadence!.Name));

    private QueueRow ToRow(RawRow r, DateTime nowLocal)
    {
        var due = User.ToLocal(r.DueAtUtc);
        return new QueueRow(r.Id, r.Type, r.StepOrder, r.StepName, r.Priority,
            (r.LeadId ?? r.ContactId)!.Value, r.LeadId != null,
            string.IsNullOrWhiteSpace(r.FirstName) ? r.LastName : $"{r.FirstName} {r.LastName}",
            r.Title, r.Company, r.CadenceId, r.CadenceName, due, Ui.DueText(due, nowLocal), due.Date < nowLocal.Date);
    }

    private static string? Trim(string? s, int max) =>
        string.IsNullOrWhiteSpace(s) ? null : (s.Trim() is var t && t.Length > max ? t[..max] : t);
}
