using CadenceHub.Infrastructure.Data;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

/// <summary>Search box in the header: leads, contacts and accounts by name, email or company.</summary>
public class SearchController(AppDbContext db) : AppController
{
    private const int PerType = 20;

    public async Task<IActionResult> Index(string? q)
    {
        var results = new List<SearchResult>();
        var term = q?.Trim() ?? "";
        if (term.Length >= 2)
        {
            results.AddRange((await db.Leads.AsNoTracking()
                    .Where(l => l.LastName.Contains(term) || (l.FirstName != null && l.FirstName.Contains(term))
                                || l.Company.Contains(term) || (l.Email != null && l.Email.Contains(term)))
                    .OrderBy(l => l.LastName).Take(PerType)
                    .Select(l => new { l.Id, l.FirstName, l.LastName, l.Company, l.Email }).ToListAsync())
                .Select(l => new SearchResult("Lead", l.Id, $"{l.FirstName} {l.LastName}".Trim(), $"{l.Company} · {l.Email}".Trim(' ', '·'), $"/Leads/Details/{l.Id}")));

            results.AddRange((await db.Contacts.AsNoTracking()
                    .Where(c => c.LastName.Contains(term) || (c.FirstName != null && c.FirstName.Contains(term))
                                || (c.Email != null && c.Email.Contains(term)))
                    .OrderBy(c => c.LastName).Take(PerType)
                    .Select(c => new { c.Id, c.FirstName, c.LastName, Account = c.Account != null ? c.Account.Name : null, c.Email }).ToListAsync())
                .Select(c => new SearchResult("Contact", c.Id, $"{c.FirstName} {c.LastName}".Trim(), $"{c.Account} · {c.Email}".Trim(' ', '·'), $"/Contacts/Details/{c.Id}")));

            results.AddRange((await db.Accounts.AsNoTracking()
                    .Where(a => a.Name.Contains(term))
                    .OrderBy(a => a.Name).Take(PerType)
                    .Select(a => new { a.Id, a.Name, a.City }).ToListAsync())
                .Select(a => new SearchResult("Account", a.Id, a.Name, a.City, $"/Accounts/Details/{a.Id}")));
        }

        ViewData["Title"] = "Search";
        return View(new SearchViewModel { Q = q, Results = results });
    }
}
