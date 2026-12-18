using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure;
using CadenceHub.Infrastructure.Booking;
using CadenceHub.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Api;

public record CadenceStatusDto(
    Guid EnrollmentId, Guid CadenceId, string CadenceName, string Status, int Step, int Steps,
    string? NextStep, string? NextStepType, DateTime? NextDueAt, string? EndReason);

public record ActivityBriefDto(string Type, string Subject, DateTime OccurredAt);

/// <summary>Who an email address belongs to in CadenceHub, with their cadence and latest activity.</summary>
public record ProspectLookupDto(
    bool Found, string? Kind, Guid? Id, string? Name, string? Title, string? Company, string? Email,
    Guid? OwnerId, string? OwnerName, string? Status, string? Url, CadenceStatusDto? Cadence, List<ActivityBriefDto> Recent);

public record MeDto(Guid Id, string Name, string Email, string TimeZoneId, string? BookingLink);

[Route("api/v1")]
public class ProspectsApiController(AppDbContext db, BookingService booking, AppUrl appUrl) : ApiControllerBase
{
    /// <summary>
    /// Finds the contact or lead with this email (a contact wins when both exist), with their current
    /// or last cadence and their three latest activities. Used by the Outlook add-in.
    /// </summary>
    [HttpGet("prospects/lookup")]
    [ProducesResponseType<ProspectLookupDto>(200), ProducesResponseType(400)]
    public async Task<IActionResult> Lookup(string? email)
    {
        var address = Clean(email)?.ToLowerInvariant();
        if (address is null) return Problem(400, "Send the email address to look up.");

        var contact = await db.Contacts.AsNoTracking().Include(c => c.Account)
            .FirstOrDefaultAsync(c => c.Email != null && c.Email.ToLower() == address);
        var lead = contact is null
            ? await db.Leads.AsNoTracking().FirstOrDefaultAsync(l => l.Email != null && l.Email.ToLower() == address)
            : null;
        ProspectBase? p = (ProspectBase?)contact ?? lead;
        if (p is null) return Ok(new ProspectLookupDto(false, null, null, null, null, null, address, null, null, null, null, null, []));

        var owner = await db.Users.AsNoTracking().Where(u => u.Id == p.OwnerId).Select(u => u.FirstName + " " + u.LastName).FirstOrDefaultAsync();
        var enrollments = db.CadenceEnrollments.AsNoTracking().Where(e => contact != null ? e.ContactId == contact.Id : e.LeadId == lead!.Id);
        var enrollment = await enrollments.Where(e => e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused)
                             .Include(e => e.Cadence).FirstOrDefaultAsync()
                         ?? await enrollments.Include(e => e.Cadence).OrderByDescending(e => e.EnrolledAtUtc).FirstOrDefaultAsync();
        CadenceStatusDto? cadence = null;
        if (enrollment is not null)
        {
            var steps = await db.CadenceSteps.CountAsync(s => s.CadenceId == enrollment.CadenceId);
            var next = await db.StepTasks.AsNoTracking().Include(t => t.Step)
                .Where(t => t.EnrollmentId == enrollment.Id && t.Status == StepTaskStatus.Open).OrderBy(t => t.DueAtUtc).FirstOrDefaultAsync();
            cadence = new CadenceStatusDto(enrollment.Id, enrollment.CadenceId, enrollment.Cadence!.Name, enrollment.Status.ToString(),
                enrollment.CurrentStepOrder, steps, next?.Step?.Name, next?.Type.ToString(), next?.DueAtUtc, enrollment.EndReason);
        }

        var recent = await db.Activities.AsNoTracking()
            .Where(a => contact != null ? a.ContactId == contact.Id : a.LeadId == lead!.Id)
            .OrderByDescending(a => a.OccurredAtUtc).Take(3)
            .Select(a => new ActivityBriefDto(a.Type == ActivityType.Event ? "Meeting" : a.Type.ToString(), a.Subject, a.OccurredAtUtc))
            .ToListAsync();

        return Ok(new ProspectLookupDto(
            true, contact is not null ? "Contact" : "Lead", p.Id, p.FullName, p.Title,
            contact is not null ? contact.Account?.Name : lead!.Company, p.Email, p.OwnerId, owner,
            lead?.Status.ToString(), appUrl.To($"/{(contact is not null ? "Contacts" : "Leads")}/Details/{p.Id}"), cadence, recent));
    }

    /// <summary>The user the key acts as, with their booking page link (null without an active page).</summary>
    [HttpGet("me")]
    public async Task<MeDto> Me()
    {
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == ActingUserId);
        return new MeDto(user.Id, user.FullName, user.Email ?? "", user.TimeZoneId, await booking.BookingLinkAsync(user.Id));
    }
}
