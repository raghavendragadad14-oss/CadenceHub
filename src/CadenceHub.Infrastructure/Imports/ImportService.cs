using System.Globalization;
using System.Text;
using System.Text.Json;
using CsvHelper;
using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Cadences;
using CadenceHub.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CadenceHub.Infrastructure.Imports;

public class ImportOptions
{
    /// <summary>Folder where uploaded files and error files are kept.</summary>
    public string Folder { get; set; } = "App_Data/imports";

    public long MaxFileBytes { get; set; } = 10 * 1024 * 1024;
}

public record ImportSettings(
    ImportTarget Target,
    Dictionary<string, string> Mapping,
    DuplicateHandling DuplicateHandling,
    Guid OwnerId,
    string? LeadSource,
    Guid? CadenceId,
    bool UseAssignmentRules = false);

/// <summary>Uploads, checks and runs prospect imports from CSV or Excel files.</summary>
public class ImportService(
    AppDbContext db,
    CadenceEngine engine,
    AssignmentService assignment,
    IClock clock,
    IOptions<ImportOptions> options,
    ILogger<ImportService> logger)
{
    private const int BatchSize = 500;

    public async Task<ImportJob> SaveUploadAsync(Stream content, string fileName, long length, Guid userId, CancellationToken ct = default)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (!SpreadsheetReader.SupportedExtensions.Contains(ext))
        {
            throw new BusinessRuleException("Upload a .csv or .xlsx file.");
        }

        if (length == 0)
        {
            throw new BusinessRuleException("The file is empty.");
        }

        if (length > options.Value.MaxFileBytes)
        {
            throw new BusinessRuleException($"The file is larger than {options.Value.MaxFileBytes / (1024 * 1024)} MB.");
        }

        Directory.CreateDirectory(options.Value.Folder);
        var job = new ImportJob
        {
            FileName = Path.GetFileName(fileName),
            OwnerId = userId,
            Status = ImportStatus.Uploaded,
        };
        job.StoredFileName = job.Id.ToString("N") + ext;

        var path = FilePath(job.StoredFileName);
        await using (var file = File.Create(path))
        {
            await content.CopyToAsync(file, ct);
        }

        try
        {
            // Read once now so a broken file is rejected straight away.
            var table = ReadTable(job);
            job.TotalRows = table.Rows.Count;
            if (table.Rows.Count == 0)
            {
                throw new BusinessRuleException("The file has a header row but no data rows.");
            }
        }
        catch (Exception ex) when (ex is not BusinessRuleException)
        {
            File.Delete(path);
            logger.LogWarning(ex, "Could not read uploaded import file {FileName}", fileName);
            throw new BusinessRuleException("The file couldn't be read. Check it is a valid CSV or Excel file.");
        }
        catch
        {
            File.Delete(path);
            throw;
        }

        db.ImportJobs.Add(job);
        await db.SaveChangesAsync(ct);
        return job;
    }

    public ImportTable ReadTable(ImportJob job)
    {
        using var stream = File.OpenRead(FilePath(job.StoredFileName));
        return SpreadsheetReader.Read(stream, job.StoredFileName);
    }

    public async Task<ImportAnalysis> AnalyzeAsync(ImportJob job, ImportTarget target, IReadOnlyDictionary<string, string> mapping, CancellationToken ct = default)
    {
        ImportValidator.ValidateMapping(mapping, target);
        var table = ReadTable(job);
        var existing = await ExistingByEmailAsync(target, ct);
        return ImportValidator.Analyze(table, mapping, target, existing);
    }

    /// <summary>Saves the user's column matches and options, before the preview.</summary>
    public async Task SaveSettingsAsync(ImportJob job, ImportSettings settings, CancellationToken ct = default)
    {
        if (job.Status != ImportStatus.Uploaded)
        {
            throw new BusinessRuleException("This import has already been started.");
        }

        ImportValidator.ValidateMapping(settings.Mapping, settings.Target);
        if (settings.CadenceId is { } cadenceId
            && !await db.Cadences.AnyAsync(c => c.Id == cadenceId && c.Status == CadenceStatus.Active, ct))
        {
            throw new BusinessRuleException("Pick an active cadence, or choose not to add prospects to a cadence.");
        }

        job.Target = settings.Target;
        job.MappingJson = JsonSerializer.Serialize(settings.Mapping);
        job.DuplicateHandling = settings.DuplicateHandling;
        job.OwnerId = settings.OwnerId;
        job.LeadSource = string.IsNullOrWhiteSpace(settings.LeadSource) ? null : settings.LeadSource.Trim();
        job.CadenceId = settings.CadenceId;
        job.UseAssignmentRules = settings.Target == ImportTarget.Lead && settings.UseAssignmentRules;
        await db.SaveChangesAsync(ct);
    }

    public static Dictionary<string, string> GetMapping(ImportJob job) =>
        job.MappingJson is null ? [] : JsonSerializer.Deserialize<Dictionary<string, string>>(job.MappingJson) ?? [];

    /// <summary>Marks the job ready to run; the caller then hands it to the background job runner.</summary>
    public async Task StartAsync(ImportJob job, CancellationToken ct = default)
    {
        if (job.Status != ImportStatus.Uploaded)
        {
            throw new BusinessRuleException("This import has already been started.");
        }

        if (job.MappingJson is null)
        {
            throw new BusinessRuleException("Match the columns before starting the import.");
        }

        ImportValidator.ValidateMapping(GetMapping(job), job.Target);
        job.Status = ImportStatus.Queued;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Runs a queued import. Called by the background job.</summary>
    public async Task RunAsync(Guid jobId, CancellationToken ct = default)
    {
        var job = await db.ImportJobs.FirstOrDefaultAsync(j => j.Id == jobId, ct);
        if (job is null || job.Status != ImportStatus.Queued)
        {
            return;
        }

        job.Status = ImportStatus.Running;
        job.StartedAtUtc = clock.UtcNow;
        await db.SaveChangesAsync(ct);

        try
        {
            await ImportRowsAsync(job, ct);
            job.Status = ImportStatus.Completed;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Import {JobId} failed", job.Id);
            db.ChangeTracker.Clear();
            job = await db.ImportJobs.FirstAsync(j => j.Id == jobId, ct);
            job.Status = ImportStatus.Failed;
            job.FailureMessage = ex is BusinessRuleException ? ex.Message : "The import stopped because of an unexpected error. Rows saved before the error are kept.";
        }

        job.FinishedAtUtc = clock.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public string FilePath(string storedFileName) => Path.Combine(options.Value.Folder, storedFileName);

    private async Task ImportRowsAsync(ImportJob job, CancellationToken ct)
    {
        var mapping = GetMapping(job);
        var table = ReadTable(job);
        var analysis = ImportValidator.Analyze(table, mapping, job.Target, await ExistingByEmailAsync(job.Target, ct));
        job.TotalRows = analysis.Total;

        var accountCache = new Dictionary<string, Account>(StringComparer.OrdinalIgnoreCase);

        // Prospects to enroll, keyed by (cadence, rep). Rule-assigned leads go to their rule's cadence when it has one.
        var enroll = new Dictionary<(Guid Cadence, Guid Rep), List<ProspectRef>>();
        var failed = new List<ImportRowResult>();
        var pending = 0;

        foreach (var row in analysis.Rows)
        {
            if (!row.IsValid)
            {
                failed.Add(row);
                continue;
            }

            if (row.ExistingId is { } existingId && job.DuplicateHandling != DuplicateHandling.CreateAnyway)
            {
                if (job.DuplicateHandling == DuplicateHandling.Skip)
                {
                    job.SkippedCount++;
                    continue;
                }

                var existing = job.Target == ImportTarget.Lead
                    ? (ProspectBase?)await db.Leads.FindAsync([existingId], ct)
                    : await db.Contacts.FindAsync([existingId], ct);
                if (existing is null)
                {
                    job.SkippedCount++;
                    continue;
                }

                await ApplyAsync(existing, row, job, accountCache, isNew: false, ct);
                AddTo(enroll, job.CadenceId, job.OwnerId, ToRef(existing));
                job.UpdatedCount++;
            }
            else
            {
                ProspectBase created = job.Target == ImportTarget.Lead ? new Lead() : new Contact();
                created.OwnerId = job.OwnerId;
                await ApplyAsync(created, row, job, accountCache, isNew: true, ct);
                var match = job.UseAssignmentRules && created is Lead newLead ? await assignment.AssignAsync(newLead, ct) : null;
                if (match is not null) job.AssignedByRulesCount++;
                AddTo(enroll, match?.CadenceId ?? job.CadenceId, created.OwnerId, ToRef(created));
                if (created is Lead lead) db.Leads.Add(lead);
                else db.Contacts.Add((Contact)created);
                job.CreatedCount++;
            }

            if (++pending >= BatchSize)
            {
                await db.SaveChangesAsync(ct);
                pending = 0;
            }
        }

        job.ErrorCount = failed.Count;
        await db.SaveChangesAsync(ct);

        if (failed.Count > 0)
        {
            job.ErrorFileName = job.Id.ToString("N") + "-errors.csv";
            await WriteErrorFileAsync(FilePath(job.ErrorFileName), table.Headers, failed, ct);
        }

        foreach (var ((cadenceId, rep), refs) in enroll)
        {
            try
            {
                var result = await engine.EnrollAsync(cadenceId, refs, rep, ct);
                job.EnrolledCount += result.Enrolled;
            }
            catch (BusinessRuleException ex)
            {
                // e.g. a rule's cadence was paused since the rule was set up: the leads stay imported.
                logger.LogWarning("Import {JobId}: couldn't add {Count} prospects to cadence {CadenceId}: {Reason}",
                    job.Id, refs.Count, cadenceId, ex.Message);
            }
        }
    }

    private static void AddTo(Dictionary<(Guid, Guid), List<ProspectRef>> enroll, Guid? cadenceId, Guid rep, ProspectRef p)
    {
        if (cadenceId is not { } id) return;
        if (!enroll.TryGetValue((id, rep), out var list)) enroll[(id, rep)] = list = [];
        list.Add(p);
    }

    private async Task ApplyAsync(
        ProspectBase p, ImportRowResult row, ImportJob job, Dictionary<string, Account> accountCache, bool isNew, CancellationToken ct)
    {
        // New records take every value; updates only overwrite with non-empty values.
        void Set(string key, Action<string> assign)
        {
            var value = row.Get(key);
            if (value is not null) assign(value);
        }

        Set("FirstName", v => p.FirstName = v);
        Set("LastName", v => p.LastName = v);
        Set("Title", v => p.Title = v);
        Set("Email", v => p.Email = v);
        Set("Phone", v => p.Phone = v);
        Set("MobilePhone", v => p.MobilePhone = v);
        Set("LinkedInUrl", v => p.LinkedInUrl = v);
        Set("City", v => p.City = v);
        Set("Country", v => p.Country = v);

        var source = row.Get("LeadSource") ?? job.LeadSource;
        if (source is not null && (isNew || p.LeadSource is null))
        {
            p.LeadSource = source;
        }

        var company = row.Get("Company");
        if (p is Lead lead && company is not null)
        {
            lead.Company = company;
        }
        else if (p is Contact contact && company is not null)
        {
            contact.AccountId = (await GetOrCreateAccountAsync(company, job.OwnerId, accountCache, ct)).Id;
        }
    }

    private async Task<Account> GetOrCreateAccountAsync(string name, Guid ownerId, Dictionary<string, Account> cache, CancellationToken ct)
    {
        if (cache.TryGetValue(name, out var cached))
        {
            return cached;
        }

        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Name == name, ct);
        if (account is null)
        {
            account = new Account { Name = name, OwnerId = ownerId };
            db.Accounts.Add(account);
        }

        cache[name] = account;
        return account;
    }

    private async Task<Dictionary<string, Guid>> ExistingByEmailAsync(ImportTarget target, CancellationToken ct)
    {
        var pairs = target == ImportTarget.Lead
            ? await db.Leads.Where(l => l.Email != null).Select(l => new { l.Email, l.Id }).ToListAsync(ct)
            : await db.Contacts.Where(c => c.Email != null).Select(c => new { c.Email, c.Id }).ToListAsync(ct);

        var result = new Dictionary<string, Guid>();
        foreach (var p in pairs)
        {
            result.TryAdd(p.Email!.ToLowerInvariant(), p.Id);
        }

        return result;
    }

    private static async Task WriteErrorFileAsync(string path, IReadOnlyList<string> headers, List<ImportRowResult> rows, CancellationToken ct)
    {
        await using var writer = new StreamWriter(path, false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        await using var csv = new CsvWriter(writer, CultureInfo.InvariantCulture);
        csv.WriteField("Row");
        foreach (var h in headers) csv.WriteField(h);
        csv.WriteField("Error");
        await csv.NextRecordAsync();

        foreach (var row in rows)
        {
            csv.WriteField(row.RowNumber);
            foreach (var value in row.Raw) csv.WriteField(value);
            csv.WriteField(string.Join("; ", row.Errors));
            await csv.NextRecordAsync();
        }

        await writer.FlushAsync(ct);
    }

    private static ProspectRef ToRef(ProspectBase p) =>
        p is Lead ? ProspectRef.ForLead(p.Id) : ProspectRef.ForContact(p.Id);
}

/// <summary>Background job wrapper so Hangfire can run an import.</summary>
public class ImportJobRunner(ImportService imports)
{
    public Task RunAsync(Guid jobId) => imports.RunAsync(jobId);
}
