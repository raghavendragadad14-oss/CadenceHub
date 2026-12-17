using CadenceHub.Infrastructure.Calls;
using System.Security.Claims;
using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Infrastructure;

/// <summary>Builds the right-hand Activity panel and the cadence panel for record pages.</summary>
public class RecordPanels(AppDbContext db, UserDirectory users, IClock clock)
{
    private const int PastLimit = 50;

    public async Task<ActivityPanelViewModel> ActivityAsync(
        ClaimsPrincipal user, string returnUrl, string? filter,
        Guid? leadId = null, Guid? contactId = null, Guid? accountId = null)
    {
        var nowUtc = clock.UtcNow;
        var nowLocal = user.ToLocal(nowUtc);
        var names = await users.AllAsync();

        // Account timelines include their contacts' activity.
        List<Guid> accountContactIds = accountId is { } aid
            ? await db.Contacts.Where(c => c.AccountId == aid).Select(c => c.Id).ToListAsync()
            : [];

        var query = db.Activities.AsNoTracking().Where(a =>
            (leadId != null && a.LeadId == leadId)
            || (contactId != null && a.ContactId == contactId)
            || (accountId != null && (a.AccountId == accountId || (a.ContactId != null && accountContactIds.Contains(a.ContactId.Value)))));

        query = filter switch
        {
            "email" => query.Where(a => a.Type == ActivityType.Email),
            "call" => query.Where(a => a.Type == ActivityType.Call),
            "linkedin" => query.Where(a => a.Type == ActivityType.LinkedIn),
            "tasks" => query.Where(a => a.Type == ActivityType.Task || a.Type == ActivityType.Event || a.Type == ActivityType.Note),
            _ => query,
        };

        var open = await query.Where(a => a.Status == ActivityStatus.Open).OrderBy(a => a.DueAtUtc).ToListAsync();
        var past = await query.Where(a => a.Status == ActivityStatus.Completed)
            .OrderByDescending(a => a.OccurredAtUtc).Take(PastLimit).ToListAsync();

        // Open cadence steps for this prospect also show as upcoming.
        var stepQuery = db.StepTasks.AsNoTracking()
            .Where(t => t.Status == StepTaskStatus.Open && t.Type != StepType.Wait
                        && t.Enrollment!.Status == EnrollmentStatus.Active
                        && ((leadId != null && t.Enrollment.LeadId == leadId)
                            || (contactId != null && t.Enrollment.ContactId == contactId)
                            || (accountId != null && t.Enrollment.ContactId != null && accountContactIds.Contains(t.Enrollment.ContactId.Value))));
        var openSteps = filter is null or "" ? await stepQuery
            .Select(t => new { t.Id, t.Type, t.StepOrder, t.DueAtUtc, StepName = t.Step!.Name, t.AssignedToId })
            .ToListAsync() : [];

        var upcoming = open.Select(a =>
            {
                var dueLocal = user.ToLocal(a.DueAtUtc ?? a.OccurredAtUtc);
                return new TimelineItem
                {
                    Id = a.Id,
                    Type = a.Type,
                    Title = a.Subject,
                    Text = a.Body,
                    WhenLocal = dueLocal,
                    WhenText = Ui.DueText(dueLocal, nowLocal) + (a.Type == ActivityType.Event ? " · " + dueLocal.ToString("HH:mm") : ""),
                    IsOverdue = dueLocal.Date < nowLocal.Date,
                    OwnerName = names.GetValueOrDefault(a.OwnerId)?.Name,
                    CanComplete = true,
                };
            })
            .Concat(openSteps.Select(s =>
            {
                var dueLocal = user.ToLocal(s.DueAtUtc);
                return new TimelineItem
                {
                    Id = s.Id,
                    Type = s.Type switch
                    {
                        StepType.Email => ActivityType.Email,
                        StepType.Call => ActivityType.Call,
                        StepType.LinkedIn => ActivityType.LinkedIn,
                        _ => ActivityType.Task,
                    },
                    Title = $"{s.Type.Label()} · step {s.StepOrder}: {s.StepName}",
                    WhenLocal = dueLocal,
                    WhenText = Ui.DueText(dueLocal, nowLocal),
                    IsOverdue = dueLocal.Date < nowLocal.Date,
                    OwnerName = names.GetValueOrDefault(s.AssignedToId)?.Name,
                    WorkUrl = $"/work-queue/Step/{s.Id}",
                };
            }))
            .OrderBy(i => i.WhenLocal)
            .ToList();

        var callIds = past.Where(a => a.PhoneCallId != null).Select(a => a.PhoneCallId!.Value).ToList();
        var callInfo = callIds.Count == 0 ? [] : await db.PhoneCalls.AsNoTracking().Where(c => callIds.Contains(c.Id))
            .Select(c => new { c.Id, c.DurationSeconds, c.ToNumber, c.HasRecording })
            .ToDictionaryAsync(c => c.Id);

        var pastItems = past.Select(a =>
        {
            var local = user.ToLocal(a.OccurredAtUtc);
            var call = a.PhoneCallId is { } pcid ? callInfo.GetValueOrDefault(pcid) : null;
            return new TimelineItem
            {
                Id = a.Id,
                Type = a.Type,
                Title = a.Subject,
                Text = a.Body,
                WhenLocal = local,
                WhenText = Ui.When(local, nowLocal),
                OwnerName = names.GetValueOrDefault(a.OwnerId)?.Name,
                CallInfo = call is null ? null
                    : (call.DurationSeconds > 0 ? CallService.FormatDuration(call.DurationSeconds) + " · " : "") + call.ToNumber,
                RecordingUrl = call is { HasRecording: true } ? $"/Calls/Recording/{call.Id}" : null,
            };
        });

        return new ActivityPanelViewModel
        {
            LeadId = leadId,
            ContactId = contactId,
            AccountId = accountId,
            ReturnUrl = returnUrl,
            Filter = filter,
            ShowQuickActions = leadId != null || contactId != null,
            Upcoming = upcoming,
            PastByMonth = pastItems.GroupBy(i => i.WhenLocal.ToString("MMMM yyyy")).ToList(),
        };
    }

    public async Task<CadencePanelViewModel> CadenceAsync(ClaimsPrincipal user, string returnUrl, Guid? leadId, Guid? contactId)
    {
        var enrollment = await db.CadenceEnrollments.AsNoTracking()
            .Include(e => e.Cadence!).ThenInclude(c => c.Steps)
            .Where(e => (leadId != null && e.LeadId == leadId) || (contactId != null && e.ContactId == contactId))
            .Where(e => e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused)
            .FirstOrDefaultAsync();

        var cadences = await ActiveCadenceOptionsAsync();

        if (enrollment is null)
        {
            return new CadencePanelViewModel
            {
                LeadId = leadId,
                ContactId = contactId,
                ReturnUrl = returnUrl,
                ActiveCadences = cadences,
                CanEnroll = true,
            };
        }

        var openTask = await db.StepTasks.AsNoTracking()
            .Where(t => t.EnrollmentId == enrollment.Id && t.Status == StepTaskStatus.Open)
            .OrderBy(t => t.DueAtUtc)
            .FirstOrDefaultAsync();

        var nowLocal = user.ToLocal(clock.UtcNow);
        return new CadencePanelViewModel
        {
            LeadId = leadId,
            ContactId = contactId,
            ReturnUrl = returnUrl,
            EnrollmentId = enrollment.Id,
            CadenceId = enrollment.CadenceId,
            CadenceName = enrollment.Cadence!.Name,
            Status = enrollment.Status,
            CurrentStepOrder = enrollment.CurrentStepOrder,
            Steps = enrollment.Cadence.Steps.OrderBy(s => s.Order)
                .Select(s => new CadenceStepChip { Order = s.Order, Type = s.Type, Name = s.Name }).ToList(),
            OpenTaskId = openTask is { Type: not StepType.Wait } ? openTask.Id : null,
            OpenTaskDueText = openTask is null ? null
                : (openTask.Type == StepType.Wait ? "Waiting until " + user.ToLocal(openTask.DueAtUtc).ToString("d MMM") : Ui.DueText(user.ToLocal(openTask.DueAtUtc), nowLocal)),
            ActiveCadences = cadences,
            CanEnroll = false,
        };
    }

    public async Task<List<CadenceHistoryRow>> HistoryAsync(ClaimsPrincipal user, Guid? leadId, Guid? contactId) =>
        (await db.CadenceEnrollments.AsNoTracking()
            .Where(e => (leadId != null && e.LeadId == leadId) || (contactId != null && e.ContactId == contactId))
            .OrderByDescending(e => e.EnrolledAtUtc)
            .Select(e => new { e.CadenceId, e.Cadence!.Name, e.EnrolledAtUtc, e.EndedAtUtc, e.Status, e.EndReason })
            .ToListAsync())
        .Select(e => new CadenceHistoryRow(e.CadenceId, e.Name, user.ToLocal(e.EnrolledAtUtc),
            e.EndedAtUtc is { } end ? user.ToLocal(end) : null, e.Status, e.EndReason))
        .ToList();

    public async Task<List<SelectListItem>> ActiveCadenceOptionsAsync() =>
        await db.Cadences.AsNoTracking()
            .Where(c => c.Status == CadenceStatus.Active && c.Steps.Any())
            .OrderBy(c => c.Name)
            .Select(c => new SelectListItem(c.Name, c.Id.ToString()))
            .ToListAsync();
}
