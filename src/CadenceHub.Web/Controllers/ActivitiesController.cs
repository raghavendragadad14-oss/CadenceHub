using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Infrastructure.Email;
using CadenceHub.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

public class ActivityInput
{
    public Guid? LeadId { get; set; }
    public Guid? ContactId { get; set; }
    public string? Subject { get; set; }
    public string? Body { get; set; }
    public StepOutcome Outcome { get; set; }
    public DateTime? Due { get; set; }
    public DateTime? Start { get; set; }
    public int DurationMinutes { get; set; } = 30;
    public bool SendInvite { get; set; }
    public string? ReturnUrl { get; set; }
}

/// <summary>Quick actions in the Activity panel: log a call, new task, new event, note, mark done.</summary>
public class ActivitiesController(AppDbContext db, EmailService email, IClock clock) : AppController
{
    [HttpPost]
    public async Task<IActionResult> LogCall(ActivityInput input) =>
        await AddAsync(input, ActivityType.Call, ActivityStatus.Completed,
            $"Call · {Ui.Label(input.Outcome == StepOutcome.None ? StepOutcome.Connected : input.Outcome)}", dueUtc: null, "Call logged.");

    [HttpPost]
    public async Task<IActionResult> NewTask(ActivityInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Subject) || input.Due is null)
        {
            Error("Enter a subject and a due date for the task.");
            return BackOrHome(input.ReturnUrl);
        }

        // A task is due at the end of the chosen day in the user's time zone.
        var dueUtc = User.LocalToUtc(input.Due.Value.Date.AddHours(18));
        return await AddAsync(input, ActivityType.Task, ActivityStatus.Open, input.Subject.Trim(), dueUtc, "Task created.");
    }

    [HttpPost]
    public async Task<IActionResult> NewEvent(ActivityInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Subject) || input.Start is null)
        {
            Error("Enter a subject and a start time for the event.");
            return BackOrHome(input.ReturnUrl);
        }

        var startUtc = User.LocalToUtc(input.Start.Value);
        if (input.SendInvite)
        {
            var minutes = Math.Clamp(input.DurationMinutes, 5, 480);
            var sent = await TryRunAsync(() => email.SendMeetingInviteAsync(
                UserId, input.LeadId, input.ContactId, input.Subject.Trim(), input.Body, startUtc, startUtc.AddMinutes(minutes)));
            if (!sent)
            {
                return BackOrHome(input.ReturnUrl);
            }
        }

        return await AddAsync(input, ActivityType.Event, ActivityStatus.Open, input.Subject.Trim(), startUtc,
            input.SendInvite ? "Event created and invite sent." : "Event created.");
    }

    [HttpPost]
    public async Task<IActionResult> AddNote(ActivityInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Body))
        {
            Error("Write something in the note first.");
            return BackOrHome(input.ReturnUrl);
        }

        return await AddAsync(input, ActivityType.Note, ActivityStatus.Completed, "Note", dueUtc: null, "Note added.");
    }

    [HttpPost]
    public async Task<IActionResult> Complete(Guid id, string? returnUrl)
    {
        var activity = await db.Activities.FindAsync(id);
        if (activity is { Status: ActivityStatus.Open })
        {
            activity.Status = ActivityStatus.Completed;
            activity.OccurredAtUtc = clock.UtcNow;
            await db.SaveChangesAsync();
            Success("Marked as done.");
        }

        return BackOrHome(returnUrl);
    }

    private async Task<IActionResult> AddAsync(
        ActivityInput input, ActivityType type, ActivityStatus status, string subject, DateTime? dueUtc, string message)
    {
        Guid? accountId = null;
        if (input.ContactId is { } cid)
        {
            accountId = await db.Contacts.Where(c => c.Id == cid).Select(c => c.AccountId).FirstOrDefaultAsync();
        }

        if (input.LeadId is null && input.ContactId is null)
        {
            return BadRequest();
        }

        db.Activities.Add(new Activity
        {
            Type = type,
            Status = status,
            Subject = subject.Length > 300 ? subject[..300] : subject,
            Body = string.IsNullOrWhiteSpace(input.Body) ? null : input.Body.Trim(),
            Outcome = type == ActivityType.Call ? (input.Outcome == StepOutcome.None ? StepOutcome.Connected : input.Outcome) : StepOutcome.None,
            OccurredAtUtc = dueUtc ?? clock.UtcNow,
            DueAtUtc = dueUtc,
            LeadId = input.LeadId,
            ContactId = input.ContactId,
            AccountId = accountId,
            OwnerId = UserId,
        });
        await db.SaveChangesAsync();
        Success(message);
        return BackOrHome(input.ReturnUrl);
    }
}
