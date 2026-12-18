using System.ComponentModel.DataAnnotations;
using CadenceHub.Core.Entities;
using CadenceHub.Core.Security;
using CadenceHub.Core.Templates;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

public class TemplateForm
{
    public Guid? Id { get; set; }
    public TemplateKind Kind { get; set; }

    [Required(ErrorMessage = "Enter a name"), StringLength(200)]
    public string Name { get; set; } = "";

    [StringLength(300)]
    public string? Subject { get; set; }

    [Required(ErrorMessage = "Write the content"), StringLength(20000)]
    public string Body { get; set; } = "";

    [StringLength(100)]
    public string? Folder { get; set; }

    public bool IsActive { get; set; } = true;
}

public record TemplateRow(Guid Id, string Name, string? Subject, string? Folder, bool IsActive, string OwnerName, int UsedBySteps, DateTime UpdatedLocal);

/// <summary>Email templates, call scripts and LinkedIn notes used by cadence steps.</summary>
public class TemplatesController(AppDbContext db, UserDirectory users) : AppController
{
    private static readonly Dictionary<string, string> SampleValues = new(StringComparer.OrdinalIgnoreCase)
    {
        ["FirstName"] = "Priya", ["LastName"] = "Sharma", ["FullName"] = "Priya Sharma", ["Company"] = "Nexa Retail",
        ["Title"] = "Procurement Head", ["City"] = "Bengaluru", ["Email"] = "priya.sharma@example.com",
        ["Sender.FirstName"] = "Raghavendra", ["Sender.Name"] = "Raghavendra G", ["Sender.Email"] = "you@company.com",
        ["Sender.BookingLink"] = "https://your-cadencehub/book/your-name",
    };

    public async Task<IActionResult> Index(TemplateKind kind = TemplateKind.Email, string? q = null)
    {
        ViewData["ActiveNav"] = "templates";
        var query = db.Templates.AsNoTracking().Where(t => t.Kind == kind);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(t => t.Name.Contains(term) || (t.Subject != null && t.Subject.Contains(term)) || (t.Folder != null && t.Folder.Contains(term)));
        }

        var names = await users.AllAsync();
        var rows = (await query.OrderBy(t => t.Folder).ThenBy(t => t.Name)
                .Select(t => new
                {
                    t.Id, t.Name, t.Subject, t.Folder, t.IsActive, t.OwnerId, t.UpdatedAtUtc, t.CreatedAtUtc,
                    Used = db.CadenceSteps.Count(s => s.TemplateId == t.Id),
                })
                .ToListAsync())
            .Select(t => new TemplateRow(t.Id, t.Name, t.Subject, t.Folder, t.IsActive,
                names.GetValueOrDefault(t.OwnerId)?.Name ?? "", t.Used, User.ToLocal(t.UpdatedAtUtc ?? t.CreatedAtUtc)))
            .ToList();

        ViewData["Kind"] = kind;
        ViewData["Q"] = q;
        ViewData["Counts"] = await db.Templates.GroupBy(t => t.Kind).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count);
        return View(rows);
    }

    public async Task<IActionResult> Details(Guid id)
    {
        var t = await db.Templates.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (t is null) return NotFound();

        ViewData["ActiveNav"] = "templates";
        ViewData["OwnerName"] = await users.NameAsync(t.OwnerId);
        ViewData["PreviewSubject"] = MergeFields.Render(t.Subject, SampleValues);
        ViewData["PreviewBody"] = MergeFields.Render(t.Body, SampleValues);
        ViewData["UsedBy"] = await db.CadenceSteps.AsNoTracking().Where(s => s.TemplateId == id)
            .Select(s => new { s.CadenceId, s.Cadence!.Name, s.Order })
            .Select(s => new Tuple<Guid, string, int>(s.CadenceId, s.Name, s.Order)).ToListAsync();
        return View(t);
    }

    [Authorize(Roles = Roles.CadenceManagers)]
    public IActionResult Create(TemplateKind kind = TemplateKind.Email) => FormView(new TemplateForm { Kind = kind });

    [HttpPost, Authorize(Roles = Roles.CadenceManagers)]
    public async Task<IActionResult> Create(TemplateForm form)
    {
        CheckFields(form);
        if (!ModelState.IsValid) return FormView(form);

        var t = new Template { OwnerId = UserId };
        Copy(form, t);
        db.Templates.Add(t);
        await db.SaveChangesAsync();
        Success($"Template \"{t.Name}\" saved.");
        return RedirectToAction(nameof(Details), new { id = t.Id });
    }

    [Authorize(Roles = Roles.CadenceManagers)]
    public async Task<IActionResult> Edit(Guid id)
    {
        var t = await db.Templates.FindAsync(id);
        return t is null
            ? NotFound()
            : FormView(new TemplateForm { Id = t.Id, Kind = t.Kind, Name = t.Name, Subject = t.Subject, Body = t.Body, Folder = t.Folder, IsActive = t.IsActive });
    }

    [HttpPost, Authorize(Roles = Roles.CadenceManagers)]
    public async Task<IActionResult> Edit(Guid id, TemplateForm form)
    {
        var t = await db.Templates.FindAsync(id);
        if (t is null) return NotFound();

        form.Id = id;
        form.Kind = t.Kind;
        CheckFields(form);
        if (!ModelState.IsValid) return FormView(form);

        Copy(form, t);
        await db.SaveChangesAsync();
        Success("Template saved.");
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Roles = Roles.CadenceManagers)]
    public async Task<IActionResult> Delete(Guid id)
    {
        var t = await db.Templates.FindAsync(id);
        if (t is null) return NotFound();

        if (await db.CadenceSteps.AnyAsync(s => s.TemplateId == id))
        {
            Error("Cadence steps use this template. Change those steps, or mark the template inactive instead.");
            return RedirectToAction(nameof(Details), new { id });
        }

        db.Templates.Remove(t);
        await db.SaveChangesAsync();
        Success($"Template \"{t.Name}\" deleted.");
        return RedirectToAction(nameof(Index), new { kind = t.Kind });
    }

    private void CheckFields(TemplateForm form)
    {
        if (form.Kind == TemplateKind.Email && string.IsNullOrWhiteSpace(form.Subject))
        {
            ModelState.AddModelError(nameof(form.Subject), "Enter a subject line");
        }

        if (form.Kind == TemplateKind.LinkedInNote && form.Body.Length > 300)
        {
            ModelState.AddModelError(nameof(form.Body), "LinkedIn connection notes can be at most 300 characters");
        }

        var unknown = MergeFields.FindUnknown(form.Subject, SampleValues).Concat(MergeFields.FindUnknown(form.Body, SampleValues)).Distinct().ToList();
        if (unknown.Count > 0)
        {
            ModelState.AddModelError(nameof(form.Body), "Unknown merge fields: " + string.Join(", ", unknown.Select(u => "{" + u + "}")));
        }
    }

    private static void Copy(TemplateForm f, Template t)
    {
        t.Kind = f.Kind;
        t.Name = f.Name.Trim();
        t.Subject = f.Kind == TemplateKind.Email ? f.Subject?.Trim() : null;
        t.Body = f.Body.Trim();
        t.Folder = string.IsNullOrWhiteSpace(f.Folder) ? null : f.Folder.Trim();
        t.IsActive = f.IsActive;
    }

    private ViewResult FormView(TemplateForm form)
    {
        ViewData["ActiveNav"] = "templates";
        return View("Form", form);
    }
}
