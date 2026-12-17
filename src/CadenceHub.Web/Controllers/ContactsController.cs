using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Web.Infrastructure;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

public class ContactsController(AppDbContext db, UserDirectory users, RecordPanels panels, IClock clock) : AppController
{
    private const int PageSize = 50;

    public async Task<IActionResult> Index(string? q, string scope = "mine", int page = 1)
    {
        ViewData["ActiveNav"] = "contacts";
        var query = db.Contacts.AsNoTracking().AsQueryable();
        if (scope != "all")
        {
            var me = UserId;
            query = query.Where(c => c.OwnerId == me);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(c => c.LastName.Contains(term) || (c.FirstName != null && c.FirstName.Contains(term))
                                     || (c.Email != null && c.Email.Contains(term))
                                     || (c.Account != null && c.Account.Name.Contains(term)));
        }

        var total = await query.CountAsync();
        page = Math.Clamp(page, 1, Math.Max(1, (int)Math.Ceiling(total / (double)PageSize)));
        var names = await users.AllAsync();

        var rows = (await query
                .OrderByDescending(c => c.CreatedAtUtc).ThenBy(c => c.LastName)
                .Skip((page - 1) * PageSize).Take(PageSize)
                .Select(c => new
                {
                    c.Id, c.FirstName, c.LastName, c.Title, c.Email, c.Phone, c.OwnerId, c.AccountId,
                    AccountName = c.Account != null ? c.Account.Name : null,
                    Enrollment = db.CadenceEnrollments
                        .Where(e => e.ContactId == c.Id && (e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused))
                        .Select(e => new { e.Cadence!.Name, e.Status })
                        .FirstOrDefault(),
                })
                .ToListAsync())
            .Select(c => new ProspectRow
            {
                Id = c.Id,
                Name = string.IsNullOrWhiteSpace(c.FirstName) ? c.LastName : $"{c.FirstName} {c.LastName}",
                Company = c.AccountName,
                AccountId = c.AccountId,
                Title = c.Title,
                Email = c.Email,
                Phone = c.Phone,
                OwnerName = names.GetValueOrDefault(c.OwnerId)?.Name ?? "",
                CadenceName = c.Enrollment?.Name,
                CadenceStatus = c.Enrollment?.Status,
            })
            .ToList();

        return View("~/Views/Leads/Index.cshtml", new ProspectListViewModel
        {
            IsLead = false,
            Rows = new Paged<ProspectRow>(rows, page, PageSize, total),
            Q = q,
            Scope = scope,
            ActiveCadences = await panels.ActiveCadenceOptionsAsync(),
            Reps = await users.OptionsAsync(UserId),
        });
    }

    public async Task<IActionResult> Details(Guid id, string? activity)
    {
        var contact = await db.Contacts.AsNoTracking().Include(c => c.Account).FirstOrDefaultAsync(c => c.Id == id);
        if (contact is null)
        {
            return NotFound();
        }

        ViewData["ActiveNav"] = "contacts";
        var url = $"/Contacts/Details/{id}";
        return View("~/Views/Shared/ProspectRecord.cshtml", new ProspectRecordViewModel
        {
            Prospect = contact,
            Company = contact.Account?.Name,
            AccountId = contact.AccountId,
            OwnerName = await users.NameAsync(contact.OwnerId),
            LocalTimeText = contact.TimeZoneId is not null && TimeZoneInfo.TryFindSystemTimeZoneById(contact.TimeZoneId, out var tz)
                ? TimeZoneInfo.ConvertTimeFromUtc(clock.UtcNow, tz).ToString("HH:mm") + " local time" : null,
            Cadence = await panels.CadenceAsync(User, url, null, id),
            Activity = await panels.ActivityAsync(User, url, activity, contactId: id),
            History = await panels.HistoryAsync(User, null, id),
        });
    }

    public async Task<IActionResult> Create(Guid? accountId) =>
        await FormView(new ProspectForm { OwnerId = UserId, AccountId = accountId });

    [HttpPost]
    public async Task<IActionResult> Create(ProspectForm form)
    {
        if (!ModelState.IsValid)
        {
            return await FormView(form);
        }

        var contact = new Contact();
        form.CopyTo(contact);
        db.Contacts.Add(contact);
        await db.SaveChangesAsync();
        Success($"Contact {contact.FullName} created.");
        return RedirectToAction(nameof(Details), new { id = contact.Id });
    }

    public async Task<IActionResult> Edit(Guid id)
    {
        var contact = await db.Contacts.FindAsync(id);
        return contact is null ? NotFound() : await FormView(ProspectForm.From(contact));
    }

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, ProspectForm form)
    {
        var contact = await db.Contacts.FindAsync(id);
        if (contact is null)
        {
            return NotFound();
        }

        if (!ModelState.IsValid)
        {
            form.Id = id;
            return await FormView(form);
        }

        form.CopyTo(contact);
        await db.SaveChangesAsync();
        Success("Contact saved.");
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Delete(Guid id)
    {
        var contact = await db.Contacts.FindAsync(id);
        if (contact is null)
        {
            return NotFound();
        }

        if (await db.CadenceEnrollments.AnyAsync(e => e.ContactId == id && (e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused)))
        {
            Error("Remove this contact from its cadence before deleting it.");
            return RedirectToAction(nameof(Details), new { id });
        }

        db.Activities.RemoveRange(db.Activities.Where(a => a.ContactId == id));
        db.CadenceEnrollments.RemoveRange(db.CadenceEnrollments.Where(e => e.ContactId == id));
        db.Contacts.Remove(contact);
        await db.SaveChangesAsync();
        Success($"Contact {contact.FullName} deleted.");
        return RedirectToAction(nameof(Index));
    }

    private async Task<IActionResult> FormView(ProspectForm form)
    {
        ViewData["ActiveNav"] = "contacts";
        var accounts = await db.Accounts.AsNoTracking().OrderBy(a => a.Name)
            .Select(a => new SelectListItem(a.Name, a.Id.ToString(), a.Id == form.AccountId))
            .ToListAsync();
        ViewData["IsLead"] = false;
        ViewData["Owners"] = await users.OptionsAsync(form.OwnerId);
        ViewData["Accounts"] = accounts;
        return View("~/Views/Shared/ProspectForm.cshtml", form);
    }
}
