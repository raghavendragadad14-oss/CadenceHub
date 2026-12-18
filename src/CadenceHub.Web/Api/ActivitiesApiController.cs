using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Api;

/// <summary>The timeline on a lead or contact: emails, calls, notes, tasks, meetings and cadence events.</summary>
[Route("api/v1/activities")]
public class ActivitiesApiController(AppDbContext db, IClock clock) : ApiControllerBase
{
    /// <summary>A prospect's timeline, newest first. Send leadId or contactId.</summary>
    [HttpGet]
    [ProducesResponseType<List<ActivityDto>>(200), ProducesResponseType(400)]
    public async Task<IActionResult> List(Guid? leadId, Guid? contactId, DateTime? since, int limit = 100)
    {
        if (leadId is null == contactId is null) return Problem(400, "Send either leadId or contactId.");
        var query = db.Activities.AsNoTracking().Where(a => leadId != null ? a.LeadId == leadId : a.ContactId == contactId);
        if (since is { } s) query = query.Where(a => a.OccurredAtUtc >= s.ToUniversalTime());
        var items = await query.OrderByDescending(a => a.OccurredAtUtc).Take(Math.Clamp(limit, 1, 500)).ToListAsync();
        return Ok(items.Select(ToDto).ToList());
    }

    /// <summary>Logs a note, call, task or meeting on a lead or contact.</summary>
    [HttpPost, Authorize(Policy = ApiPolicies.Write)]
    [ProducesResponseType<ActivityDto>(201), ProducesResponseType(400), ProducesResponseType(404)]
    public async Task<IActionResult> Create(ActivityInput input)
    {
        if (input.LeadId is null == input.ContactId is null) return Problem(400, "Send either leadId or contactId.");
        Guid? accountId = null;
        if (input.LeadId is { } lid && !await db.Leads.AnyAsync(l => l.Id == lid)) return NotFound();
        if (input.ContactId is { } cid)
        {
            var contact = await db.Contacts.Where(c => c.Id == cid).Select(c => new { c.AccountId }).FirstOrDefaultAsync();
            if (contact is null) return NotFound();
            accountId = contact.AccountId;
        }

        var callOutcomes = new[] { StepOutcome.Connected, StepOutcome.LeftVoicemail, StepOutcome.NoAnswer, StepOutcome.WrongNumber };
        if (input.Type == ApiActivityType.Call && input.Outcome is { } o && !callOutcomes.Contains(o))
        {
            return Problem(400, "A call's outcome is Connected, LeftVoicemail, NoAnswer or WrongNumber.");
        }

        var at = input.At?.ToUniversalTime() ?? clock.UtcNow;
        var (type, open, subject) = input.Type switch
        {
            ApiActivityType.Call => (ActivityType.Call, false, "Call"),
            ApiActivityType.Task => (ActivityType.Task, true, "Task"),
            ApiActivityType.Meeting => (ActivityType.Event, at > clock.UtcNow, "Meeting"),
            _ => (ActivityType.Note, false, "Note"),
        };
        var activity = new Activity
        {
            Type = type,
            Status = open ? ActivityStatus.Open : ActivityStatus.Completed,
            Subject = Clean(input.Subject) ?? subject,
            Body = Clean(input.Body),
            Outcome = type == ActivityType.Call ? input.Outcome ?? StepOutcome.Connected : StepOutcome.None,
            OccurredAtUtc = at,
            DueAtUtc = open ? at : null,
            LeadId = input.LeadId,
            ContactId = input.ContactId,
            AccountId = accountId,
            OwnerId = ActingUserId,
        };
        db.Activities.Add(activity);
        await db.SaveChangesAsync();
        return Created($"/api/v1/activities?{(input.LeadId is not null ? "leadId=" + input.LeadId : "contactId=" + input.ContactId)}", ToDto(activity));
    }

    private static ActivityDto ToDto(Activity a) => new(
        a.Id, a.Type == ActivityType.Event ? "Meeting" : a.Type.ToString(), a.Subject, a.Body,
        a.Outcome == StepOutcome.None ? null : a.Outcome.ToString(), a.OccurredAtUtc, a.DueAtUtc,
        a.Status == ActivityStatus.Completed, a.LeadId, a.ContactId, a.OwnerId);
}

[Route("api/v1/users")]
public class UsersApiController(Microsoft.AspNetCore.Identity.UserManager<CadenceHub.Infrastructure.Identity.AppUser> users) : ApiControllerBase
{
    /// <summary>Active users, for picking owners.</summary>
    [HttpGet]
    public async Task<List<UserDto>> List() =>
        (await users.Users.AsNoTracking().Where(u => u.IsActive).OrderBy(u => u.FirstName).ThenBy(u => u.LastName).ToListAsync())
            .Select(u => new UserDto(u.Id, u.FullName, u.Email ?? "", u.TimeZoneId)).ToList();
}
