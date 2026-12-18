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

/// <summary>Leads: people you're prospecting who aren't linked to an account yet.</summary>
[Route("api/v1/leads")]
public class LeadsApiController(AppDbContext db, AssignmentService assignment, CadenceEngine engine, UserManager<AppUser> users) : ApiControllerBase
{
    /// <summary>Lists leads, newest first. Filter by text, status, owner or last change.</summary>
    [HttpGet]
    public async Task<PagedResult<LeadDto>> List(
        string? q, LeadStatus? status, Guid? ownerId, DateTime? updatedSince, string? email, int page = 1, int pageSize = 50)
    {
        var query = db.Leads.AsNoTracking();
        if (Clean(q) is { } text)
        {
            query = query.Where(l => l.LastName.Contains(text) || (l.FirstName != null && l.FirstName.Contains(text))
                                     || l.Company.Contains(text) || (l.Email != null && l.Email.Contains(text)));
        }

        if (Clean(email) is { } e) query = query.Where(l => l.Email == e);
        if (status is { } s) query = query.Where(l => l.Status == s);
        if (ownerId is { } o) query = query.Where(l => l.OwnerId == o);
        if (updatedSince is { } since) query = query.Where(l => (l.UpdatedAtUtc ?? l.CreatedAtUtc) >= since.ToUniversalTime());

        var total = await query.CountAsync();
        var items = await query.OrderByDescending(l => l.CreatedAtUtc).ThenBy(l => l.Id)
            .Skip((Page(page) - 1) * Size(pageSize)).Take(Size(pageSize)).ToListAsync();
        return new PagedResult<LeadDto>(items.Select(LeadDto.From).ToList(), Page(page), Size(pageSize), total);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType<LeadDto>(200), ProducesResponseType(404)]
    public async Task<IActionResult> Get(Guid id) =>
        await db.Leads.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id) is { } lead ? Ok(LeadDto.From(lead)) : NotFound();

    /// <summary>
    /// Creates a lead. A lead whose email already exists is refused with 409 and the existing id,
    /// unless allowDuplicate=true.
    /// </summary>
    [HttpPost, Authorize(Policy = ApiPolicies.Write)]
    [ProducesResponseType<LeadCreated>(201), ProducesResponseType(400), ProducesResponseType(409)]
    public async Task<IActionResult> Create(LeadInput input, bool allowDuplicate = false)
    {
        if (Clean(input.LastName) is null) ModelState.AddModelError(nameof(input.LastName), "Last name is required.");
        if (Clean(input.Company) is null) ModelState.AddModelError(nameof(input.Company), "Company is required.");
        await CheckOwnerAsync(input.OwnerId);
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        if (!allowDuplicate && Clean(input.Email) is { } email
            && await db.Leads.Where(l => l.Email == email).Select(l => (Guid?)l.Id).FirstOrDefaultAsync() is { } existing)
        {
            return Conflict(new { title = "A lead with that email already exists.", status = 409, existingId = existing });
        }

        var lead = new Lead { OwnerId = input.OwnerId ?? ActingUserId, Status = input.Status ?? LeadStatus.New };
        Apply(input, lead);
        var match = input.AssignByRules ? await assignment.AssignAsync(lead) : null;
        db.Leads.Add(lead);
        await db.SaveChangesAsync();

        var added = false;
        var cadenceId = input.CadenceId ?? match?.CadenceId;
        if (cadenceId is { } cid)
        {
            try
            {
                added = (await engine.EnrollAsync(cid, [ProspectRef.ForLead(lead.Id)], lead.OwnerId)).Enrolled > 0;
            }
            catch (BusinessRuleException) when (input.CadenceId is null)
            {
                // The rule's cadence isn't active any more: the lead is still created.
            }
            catch (BusinessRuleException ex)
            {
                return Created($"/api/v1/leads/{lead.Id}", new { lead = LeadDto.From(lead), assignedByRule = match?.RuleName, addedToCadence = false, warning = ex.Message });
            }
        }

        return Created($"/api/v1/leads/{lead.Id}", new LeadCreated(LeadDto.From(lead), match?.RuleName, added));
    }

    /// <summary>Changes a lead. Only the fields you send change.</summary>
    [HttpPatch("{id:guid}"), Authorize(Policy = ApiPolicies.Write)]
    [ProducesResponseType<LeadDto>(200), ProducesResponseType(400), ProducesResponseType(404)]
    public async Task<IActionResult> Update(Guid id, LeadInput input)
    {
        var lead = await db.Leads.FirstOrDefaultAsync(l => l.Id == id);
        if (lead is null) return NotFound();
        if (input.LastName is not null && Clean(input.LastName) is null) ModelState.AddModelError(nameof(input.LastName), "Last name can't be empty.");
        if (input.Company is not null && Clean(input.Company) is null) ModelState.AddModelError(nameof(input.Company), "Company can't be empty.");
        await CheckOwnerAsync(input.OwnerId);
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        Apply(input, lead);
        if (input.Status is { } s) lead.Status = s;
        if (input.OwnerId is { } o) lead.OwnerId = o;
        await db.SaveChangesAsync();
        return Ok(LeadDto.From(lead));
    }

    private static void Apply(LeadInput input, Lead lead)
    {
        ApiMapping.Apply(input, lead);
        if (input.Company is not null) lead.Company = input.Company.Trim();
    }

    private async Task CheckOwnerAsync(Guid? ownerId)
    {
        if (ownerId is { } o && await users.FindByIdAsync(o.ToString()) is not { IsActive: true })
        {
            ModelState.AddModelError(nameof(ProspectInput.OwnerId), "Owner must be an active user. GET /api/v1/users lists them.");
        }
    }
}

public static class ApiMapping
{
    /// <summary>Copies the fields that were sent; "" clears an optional field.</summary>
    public static void Apply(ProspectInput input, ProspectBase p)
    {
        static string? Opt(string? sent, string? current) => sent is null ? current : string.IsNullOrWhiteSpace(sent) ? null : sent.Trim();

        p.FirstName = Opt(input.FirstName, p.FirstName);
        if (!string.IsNullOrWhiteSpace(input.LastName)) p.LastName = input.LastName.Trim();
        p.Title = Opt(input.Title, p.Title);
        p.Email = Opt(input.Email, p.Email);
        p.Phone = Opt(input.Phone, p.Phone);
        p.MobilePhone = Opt(input.MobilePhone, p.MobilePhone);
        p.LinkedInUrl = Opt(input.LinkedInUrl, p.LinkedInUrl);
        p.City = Opt(input.City, p.City);
        p.Country = Opt(input.Country, p.Country);
        p.LeadSource = Opt(input.LeadSource, p.LeadSource);
        if (input.DoNotCall is { } dnc) p.DoNotCall = dnc;
        if (input.EmailOptOut is { } opt) p.EmailOptOut = opt;
    }
}
