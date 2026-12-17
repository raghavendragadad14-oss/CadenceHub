using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Cadences;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Web.Infrastructure;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

public class LeadsController(
    AppDbContext db, UserDirectory users, RecordPanels panels, IClock clock,
    AssignmentService assignment, CadenceEngine engine) : AppController
{
    private const int PageSize = 50;

    public async Task<IActionResult> Index(string? q, string scope = "mine", LeadStatus? status = null, int page = 1)
    {
        ViewData["ActiveNav"] = "leads";
        var query = db.Leads.AsNoTracking().AsQueryable();
        if (scope != "all")
        {
            var me = UserId;
            query = query.Where(l => l.OwnerId == me);
        }

        if (status is { } st)
        {
            query = query.Where(l => l.Status == st);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(l => l.LastName.Contains(term) || (l.FirstName != null && l.FirstName.Contains(term))
                                     || l.Company.Contains(term) || (l.Email != null && l.Email.Contains(term)));
        }

        var total = await query.CountAsync();
        page = Math.Clamp(page, 1, Math.Max(1, (int)Math.Ceiling(total / (double)PageSize)));
        var names = await users.AllAsync();

        var rows = (await query
                .OrderByDescending(l => l.CreatedAtUtc).ThenBy(l => l.LastName)
                .Skip((page - 1) * PageSize).Take(PageSize)
                .Select(l => new
                {
                    l.Id, l.FirstName, l.LastName, l.Company, l.Title, l.Email, l.Phone, l.Status, l.LeadSource, l.OwnerId,
                    Enrollment = db.CadenceEnrollments
                        .Where(e => e.LeadId == l.Id && (e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused))
                        .Select(e => new { e.Cadence!.Name, e.Status })
                        .FirstOrDefault(),
                })
                .ToListAsync())
            .Select(l => new ProspectRow
            {
                Id = l.Id,
                Name = string.IsNullOrWhiteSpace(l.FirstName) ? l.LastName : $"{l.FirstName} {l.LastName}",
                Company = l.Company,
                Title = l.Title,
                Email = l.Email,
                Phone = l.Phone,
                Status = l.Status,
                LeadSource = l.LeadSource,
                OwnerName = names.GetValueOrDefault(l.OwnerId)?.Name ?? "",
                CadenceName = l.Enrollment?.Name,
                CadenceStatus = l.Enrollment?.Status,
            })
            .ToList();

        return View(new ProspectListViewModel
        {
            IsLead = true,
            Rows = new Paged<ProspectRow>(rows, page, PageSize, total),
            Q = q,
            Scope = scope,
            Status = status,
            ActiveCadences = await panels.ActiveCadenceOptionsAsync(),
            Reps = await users.OptionsAsync(UserId),
        });
    }

    public async Task<IActionResult> Details(Guid id, string? activity)
    {
        var lead = await db.Leads.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id);
        if (lead is null)
        {
            return NotFound();
        }

        ViewData["ActiveNav"] = "leads";
        var url = $"/Leads/Details/{id}";
        return View("~/Views/Shared/ProspectRecord.cshtml", new ProspectRecordViewModel
        {
            Prospect = lead,
            Company = lead.Company,
            OwnerName = await users.NameAsync(lead.OwnerId),
            LocalTimeText = ProspectTime(lead.TimeZoneId),
            Cadence = await panels.CadenceAsync(User, url, id, null),
            Activity = await panels.ActivityAsync(User, url, activity, leadId: id),
            History = await panels.HistoryAsync(User, id, null),
        });
    }

    public async Task<IActionResult> Create() => await FormView(new ProspectForm { OwnerId = UserId });

    [HttpPost]
    public async Task<IActionResult> Create(ProspectForm form)
    {
        if (string.IsNullOrWhiteSpace(form.Company))
        {
            ModelState.AddModelError(nameof(form.Company), "Enter the company");
        }

        if (!ModelState.IsValid)
        {
            return await FormView(form);
        }

        var lead = new Lead();
        form.CopyTo(lead);
        var match = form.UseAssignmentRules ? await assignment.AssignAsync(lead) : null;
        db.Leads.Add(lead);
        await db.SaveChangesAsync();

        var message = $"Lead {lead.FullName} created.";
        if (match is not null)
        {
            message += $" Assigned to {await users.NameAsync(match.OwnerId)} by the rule \"{match.RuleName}\".";
            if (match.CadenceId is { } cadenceId)
            {
                try
                {
                    var result = await engine.EnrollAsync(cadenceId, [new ProspectRef(lead.Id, null)], match.OwnerId);
                    if (result.Enrolled > 0) message += " Added to the rule's cadence.";
                }
                catch (BusinessRuleException ex)
                {
                    message += $" Not added to the rule's cadence: {ex.Message}";
                }
            }
        }
        else if (form.UseAssignmentRules)
        {
            message += " No assignment rule matched, so you kept the owner you picked.";
        }

        Success(message);
        return RedirectToAction(nameof(Details), new { id = lead.Id });
    }

    public async Task<IActionResult> Edit(Guid id)
    {
        var lead = await db.Leads.FindAsync(id);
        return lead is null ? NotFound() : await FormView(ProspectForm.From(lead));
    }

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, ProspectForm form)
    {
        var lead = await db.Leads.FindAsync(id);
        if (lead is null)
        {
            return NotFound();
        }

        if (string.IsNullOrWhiteSpace(form.Company))
        {
            ModelState.AddModelError(nameof(form.Company), "Enter the company");
        }

        if (!ModelState.IsValid)
        {
            form.Id = id;
            return await FormView(form);
        }

        form.CopyTo(lead);
        await db.SaveChangesAsync();
        Success("Lead saved.");
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Delete(Guid id)
    {
        var lead = await db.Leads.FindAsync(id);
        if (lead is null)
        {
            return NotFound();
        }

        if (await db.CadenceEnrollments.AnyAsync(e => e.LeadId == id && (e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused)))
        {
            Error("Remove this lead from its cadence before deleting it.");
            return RedirectToAction(nameof(Details), new { id });
        }

        db.Activities.RemoveRange(db.Activities.Where(a => a.LeadId == id));
        db.CadenceEnrollments.RemoveRange(db.CadenceEnrollments.Where(e => e.LeadId == id));
        db.Leads.Remove(lead);
        await db.SaveChangesAsync();
        Success($"Lead {lead.FullName} deleted.");
        return RedirectToAction(nameof(Index));
    }

    private async Task<IActionResult> FormView(ProspectForm form)
    {
        ViewData["ActiveNav"] = "leads";
        ViewData["IsLead"] = true;
        ViewData["Owners"] = await users.OptionsAsync(form.OwnerId);
        ViewData["Accounts"] = new List<SelectListItem>();
        ViewData["HasRules"] = form.Id is null && await assignment.HasActiveRulesAsync();
        return View("~/Views/Shared/ProspectForm.cshtml", form);
    }

    private string? ProspectTime(string? timeZoneId) =>
        timeZoneId is not null && TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var tz)
            ? TimeZoneInfo.ConvertTimeFromUtc(clock.UtcNow, tz).ToString("HH:mm") + " local time"
            : null;
}
