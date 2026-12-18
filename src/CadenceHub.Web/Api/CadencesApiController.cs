using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Cadences;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Api;

[Route("api/v1/cadences")]
public class CadencesApiController(AppDbContext db, CadenceEngine engine, UserManager<AppUser> users) : ApiControllerBase
{
    /// <summary>Lists cadences that aren't archived. Only active ones accept prospects.</summary>
    [HttpGet]
    public async Task<List<CadenceDto>> List() =>
        await db.Cadences.AsNoTracking().Where(c => c.Status != CadenceStatus.Archived).OrderBy(c => c.Name)
            .Select(c => new CadenceDto(c.Id, c.Name, c.Status.ToString(), c.Steps.Count,
                c.Enrollments.Count(e => e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused)))
            .ToListAsync();

    /// <summary>
    /// Adds leads and contacts to a cadence. Prospects already in a cadence are skipped.
    /// Without assignedToUserId, each prospect's owner works their steps.
    /// </summary>
    [HttpPost("{id:guid}/enrollments"), Authorize(Policy = ApiPolicies.Write)]
    [ProducesResponseType<EnrollResultDto>(200), ProducesResponseType(400), ProducesResponseType(404)]
    public async Task<IActionResult> Enroll(Guid id, EnrollInput input)
    {
        if (!await db.Cadences.AnyAsync(c => c.Id == id)) return NotFound();
        var total = input.LeadIds.Count + input.ContactIds.Count;
        if (total == 0 || total > 500) return Problem(400, "Send between 1 and 500 leadIds and contactIds.");
        if (input.AssignedToUserId is { } rep && await users.FindByIdAsync(rep.ToString()) is not { IsActive: true })
        {
            return Problem(400, "assignedToUserId must be an active user.");
        }

        try
        {
            if (input.AssignedToUserId is { } assignee)
            {
                var refs = input.LeadIds.Select(ProspectRef.ForLead).Concat(input.ContactIds.Select(ProspectRef.ForContact)).ToList();
                var r = await engine.EnrollAsync(id, refs, assignee);
                return Ok(new EnrollResultDto(r.Enrolled, r.AlreadyInCadence, r.NotFound));
            }

            // Group by owner so each owner works their own prospects.
            var leadOwners = await db.Leads.Where(l => input.LeadIds.Contains(l.Id)).Select(l => new { l.Id, l.OwnerId }).ToListAsync();
            var contactOwners = await db.Contacts.Where(c => input.ContactIds.Contains(c.Id)).Select(c => new { c.Id, c.OwnerId }).ToListAsync();
            int enrolled = 0, already = 0;
            var groups = leadOwners.Select(l => (l.OwnerId, Ref: ProspectRef.ForLead(l.Id)))
                .Concat(contactOwners.Select(c => (c.OwnerId, Ref: ProspectRef.ForContact(c.Id))))
                .GroupBy(x => x.OwnerId);
            foreach (var g in groups)
            {
                var r = await engine.EnrollAsync(id, g.Select(x => x.Ref).ToList(), g.Key);
                enrolled += r.Enrolled;
                already += r.AlreadyInCadence;
            }

            var found = leadOwners.Count + contactOwners.Count;
            if (found == 0) await engine.EnrollAsync(id, [], ActingUserId); // still reports an inactive cadence
            return Ok(new EnrollResultDto(enrolled, already, input.LeadIds.Distinct().Count() + input.ContactIds.Distinct().Count() - found));
        }
        catch (BusinessRuleException ex)
        {
            return Problem(400, ex.Message);
        }
    }
}
