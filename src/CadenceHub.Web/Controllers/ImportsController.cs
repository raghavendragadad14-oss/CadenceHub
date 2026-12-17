using System.Text;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Infrastructure.Imports;
using CadenceHub.Web.Infrastructure;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

/// <summary>Import wizard: upload → match columns → preview → run in the background → results.</summary>
public class ImportsController(
    AppDbContext db,
    ImportService imports,
    IJobScheduler jobs,
    UserDirectory users,
    RecordPanels panels) : AppController
{
    public async Task<IActionResult> Index()
    {
        ViewData["ActiveNav"] = "leads";
        var list = await db.ImportJobs.AsNoTracking().OrderByDescending(j => j.CreatedAtUtc).Take(100).ToListAsync();
        ViewData["Users"] = await users.AllAsync();
        return View(list);
    }

    public IActionResult New(ImportTarget target = ImportTarget.Lead)
    {
        ViewData["ActiveNav"] = target == ImportTarget.Lead ? "leads" : "contacts";
        return View(target);
    }

    [HttpPost]
    [RequestSizeLimit(12 * 1024 * 1024)]
    public async Task<IActionResult> Upload(IFormFile? file, ImportTarget target)
    {
        if (file is null || file.Length == 0)
        {
            Error("Choose a CSV or Excel file to upload.");
            return RedirectToAction(nameof(New), new { target });
        }

        ImportJob? job = null;
        var ok = await TryRunAsync(async () =>
        {
            await using var stream = file.OpenReadStream();
            job = await imports.SaveUploadAsync(stream, file.FileName, file.Length, UserId);
            job.Target = target;
            await db.SaveChangesAsync();
        });

        return ok ? RedirectToAction(nameof(Map), new { id = job!.Id }) : RedirectToAction(nameof(New), new { target });
    }

    public async Task<IActionResult> Map(Guid id)
    {
        var job = await db.ImportJobs.FindAsync(id);
        if (job is null) return NotFound();
        if (job.Status != ImportStatus.Uploaded) return RedirectToAction(nameof(Status), new { id });

        var table = imports.ReadTable(job);
        var saved = ImportService.GetMapping(job);
        ViewData["ActiveNav"] = job.Target == ImportTarget.Lead ? "leads" : "contacts";
        return View(new ImportMapViewModel
        {
            Job = job,
            Headers = table.Headers,
            SampleRows = table.Rows.Take(3).ToList(),
            Mapping = saved.Count > 0 ? saved : ImportFields.SuggestMapping(table.Headers),
            Owners = await users.OptionsAsync(job.OwnerId),
            Cadences = await panels.ActiveCadenceOptionsAsync(),
            HasAssignmentRules = await db.AssignmentRules.AnyAsync(r => r.IsActive),
        });
    }

    [HttpPost]
    public async Task<IActionResult> Map(Guid id, ImportMapForm form)
    {
        var job = await db.ImportJobs.FindAsync(id);
        if (job is null) return NotFound();

        var headers = imports.ReadTable(job).Headers;
        var mapping = new Dictionary<string, string>();
        for (var i = 0; i < headers.Count; i++)
        {
            mapping[headers[i]] = i < form.Fields.Count ? form.Fields[i] ?? ImportFields.Ignore : ImportFields.Ignore;
        }

        var ok = await TryRunAsync(() => imports.SaveSettingsAsync(job, new ImportSettings(
            form.Target, mapping, form.DuplicateHandling, form.OwnerId, form.LeadSource, form.CadenceId, form.UseAssignmentRules)));

        if (!ok)
        {
            // Keep what the user picked so they only fix the problem.
            job.Target = form.Target;
            job.MappingJson = System.Text.Json.JsonSerializer.Serialize(mapping);
            await db.SaveChangesAsync();
            return RedirectToAction(nameof(Map), new { id });
        }

        return RedirectToAction(nameof(Preview), new { id });
    }

    public async Task<IActionResult> Preview(Guid id)
    {
        var job = await db.ImportJobs.FindAsync(id);
        if (job is null) return NotFound();
        if (job.Status != ImportStatus.Uploaded) return RedirectToAction(nameof(Status), new { id });

        ImportAnalysis? analysis = null;
        var mapping = ImportService.GetMapping(job);
        if (!await TryRunAsync(async () => analysis = await imports.AnalyzeAsync(job, job.Target, mapping)))
        {
            return RedirectToAction(nameof(Map), new { id });
        }

        ViewData["ActiveNav"] = job.Target == ImportTarget.Lead ? "leads" : "contacts";
        return View(new ImportPreviewViewModel
        {
            Job = job,
            Analysis = analysis!,
            OwnerName = await users.NameAsync(job.OwnerId),
            CadenceName = job.CadenceId is { } cid ? await db.Cadences.Where(c => c.Id == cid).Select(c => c.Name).FirstOrDefaultAsync() : null,
            Matches = mapping.Where(m => m.Value != ImportFields.Ignore)
                .Select(m => (m.Key, ImportFields.Find(m.Value)?.Label ?? m.Value)).ToList(),
        });
    }

    [HttpPost]
    public async Task<IActionResult> Start(Guid id)
    {
        var job = await db.ImportJobs.FindAsync(id);
        if (job is null) return NotFound();

        if (await TryRunAsync(() => imports.StartAsync(job)))
        {
            jobs.EnqueueImport(job.Id);
        }

        return RedirectToAction(nameof(Status), new { id });
    }

    public async Task<IActionResult> Status(Guid id)
    {
        var job = await db.ImportJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id);
        if (job is null) return NotFound();
        if (job.Status == ImportStatus.Uploaded) return RedirectToAction(nameof(Map), new { id });

        ViewData["ActiveNav"] = job.Target == ImportTarget.Lead ? "leads" : "contacts";
        return View(new ImportStatusViewModel
        {
            Job = job,
            CadenceName = job.CadenceId is { } cid ? await db.Cadences.Where(c => c.Id == cid).Select(c => c.Name).FirstOrDefaultAsync() : null,
        });
    }

    public async Task<IActionResult> Errors(Guid id)
    {
        var job = await db.ImportJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id);
        if (job?.ErrorFileName is null) return NotFound();

        var path = imports.FilePath(job.ErrorFileName);
        if (!System.IO.File.Exists(path)) return NotFound();

        var name = Path.GetFileNameWithoutExtension(job.FileName) + " - rows not imported.csv";
        return PhysicalFile(path, "text/csv", name);
    }

    /// <summary>A sample CSV with the expected columns.</summary>
    [HttpGet]
    public IActionResult Sample(ImportTarget target = ImportTarget.Lead)
    {
        var csv = new StringBuilder();
        csv.AppendLine("First Name,Last Name,Company,Title,Email,Phone,Mobile,LinkedIn URL,City,Country,Lead Source");
        csv.AppendLine("Priya,Sharma,Nexa Retail,Procurement Head,priya.sharma@example.com,+91 98450 12345,,https://www.linkedin.com/in/example,Bengaluru,India,Web form");
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
        return File(bytes, "text/csv", target == ImportTarget.Lead ? "leads-sample.csv" : "contacts-sample.csv");
    }
}
