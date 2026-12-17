using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Web.Infrastructure;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

public class AccountsController(AppDbContext db, UserDirectory users, RecordPanels panels) : AppController
{
    private const int PageSize = 50;

    public async Task<IActionResult> Index(string? q, int page = 1)
    {
        ViewData["ActiveNav"] = "accounts";
        var query = db.Accounts.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(a => a.Name.Contains(term) || (a.City != null && a.City.Contains(term)));
        }

        var total = await query.CountAsync();
        page = Math.Clamp(page, 1, Math.Max(1, (int)Math.Ceiling(total / (double)PageSize)));
        var names = await users.AllAsync();
        var rows = (await query.OrderBy(a => a.Name)
                .Skip((page - 1) * PageSize).Take(PageSize)
                .Select(a => new { a.Id, a.Name, a.Industry, a.City, Contacts = a.Contacts.Count, a.OwnerId })
                .ToListAsync())
            .Select(a => new AccountRow(a.Id, a.Name, a.Industry, a.City, a.Contacts, names.GetValueOrDefault(a.OwnerId)?.Name ?? ""))
            .ToList();

        return View(new AccountListViewModel { Rows = new Paged<AccountRow>(rows, page, PageSize, total), Q = q });
    }

    public async Task<IActionResult> Details(Guid id, string? activity)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id);
        if (account is null)
        {
            return NotFound();
        }

        ViewData["ActiveNav"] = "accounts";
        var names = await users.AllAsync();
        var contacts = (await db.Contacts.AsNoTracking().Where(c => c.AccountId == id)
                .OrderBy(c => c.LastName)
                .Select(c => new
                {
                    c.Id, c.FirstName, c.LastName, c.Title, c.Email, c.Phone, c.OwnerId,
                    Enrollment = db.CadenceEnrollments
                        .Where(e => e.ContactId == c.Id && (e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused))
                        .Select(e => new { e.Cadence!.Name, e.Status }).FirstOrDefault(),
                })
                .ToListAsync())
            .Select(c => new ProspectRow
            {
                Id = c.Id,
                Name = string.IsNullOrWhiteSpace(c.FirstName) ? c.LastName : $"{c.FirstName} {c.LastName}",
                Title = c.Title,
                Email = c.Email,
                Phone = c.Phone,
                OwnerName = names.GetValueOrDefault(c.OwnerId)?.Name ?? "",
                CadenceName = c.Enrollment?.Name,
                CadenceStatus = c.Enrollment?.Status,
            })
            .ToList();

        return View(new AccountRecordViewModel
        {
            Account = account,
            OwnerName = names.GetValueOrDefault(account.OwnerId)?.Name ?? "",
            Contacts = contacts,
            Activity = await panels.ActivityAsync(User, $"/Accounts/Details/{id}", activity, accountId: id),
        });
    }

    public async Task<IActionResult> Create() => await FormView(new AccountForm { OwnerId = UserId });

    [HttpPost]
    public async Task<IActionResult> Create(AccountForm form)
    {
        if (!ModelState.IsValid)
        {
            return await FormView(form);
        }

        var account = new Account();
        Copy(form, account);
        db.Accounts.Add(account);
        await db.SaveChangesAsync();
        Success($"Account {account.Name} created.");
        return RedirectToAction(nameof(Details), new { id = account.Id });
    }

    public async Task<IActionResult> Edit(Guid id)
    {
        var a = await db.Accounts.FindAsync(id);
        return a is null
            ? NotFound()
            : await FormView(new AccountForm
            {
                Id = a.Id, Name = a.Name, Website = a.Website, Industry = a.Industry, Phone = a.Phone,
                City = a.City, Country = a.Country, Employees = a.Employees, OwnerId = a.OwnerId,
            });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, AccountForm form)
    {
        var account = await db.Accounts.FindAsync(id);
        if (account is null)
        {
            return NotFound();
        }

        if (!ModelState.IsValid)
        {
            form.Id = id;
            return await FormView(form);
        }

        Copy(form, account);
        await db.SaveChangesAsync();
        Success("Account saved.");
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Delete(Guid id)
    {
        var account = await db.Accounts.FindAsync(id);
        if (account is null)
        {
            return NotFound();
        }

        if (await db.Contacts.AnyAsync(c => c.AccountId == id))
        {
            Error("This account still has contacts. Move or delete them first.");
            return RedirectToAction(nameof(Details), new { id });
        }

        db.Activities.RemoveRange(db.Activities.Where(a => a.AccountId == id));
        db.Accounts.Remove(account);
        await db.SaveChangesAsync();
        Success($"Account {account.Name} deleted.");
        return RedirectToAction(nameof(Index));
    }

    private static void Copy(AccountForm f, Account a)
    {
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        a.Name = f.Name.Trim();
        a.Website = Clean(f.Website);
        a.Industry = Clean(f.Industry);
        a.Phone = Clean(f.Phone);
        a.City = Clean(f.City);
        a.Country = Clean(f.Country);
        a.Employees = f.Employees;
        a.OwnerId = f.OwnerId;
    }

    private async Task<IActionResult> FormView(AccountForm form)
    {
        ViewData["ActiveNav"] = "accounts";
        ViewData["Owners"] = await users.OptionsAsync(form.OwnerId);
        return View("Form", form);
    }
}
