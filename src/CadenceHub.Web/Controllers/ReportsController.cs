using System.Globalization;
using System.Text;
using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Entities;
using CadenceHub.Core.Security;
using CadenceHub.Infrastructure.Calls;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Infrastructure.Reports;
using CadenceHub.Web.Infrastructure;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

/// <summary>
/// Activity and cadence reports. Admins and cadence creators see everyone (or pick a rep);
/// reps see only their own numbers.
/// </summary>
public class ReportsController(ReportService reports, AppDbContext db, UserDirectory users, IClock clock) : AppController
{
    private bool SeesEveryone => User.IsInRole(Roles.Admin) || User.IsInRole(Roles.CadenceCreator);

    public async Task<IActionResult> Index([FromQuery] ReportQuery q)
    {
        var (filter, page) = await BuildAsync(q, "overview");
        var overview = await reports.OverviewAsync(filter);
        var names = await users.AllAsync();
        return View(new ReportOverviewViewModel
        {
            Page = page,
            Report = overview,
            RepNames = overview.Reps.ToDictionary(r => r.UserId, r => names.TryGetValue(r.UserId, out var n) ? n.Name : "Former user"),
        });
    }

    public async Task<IActionResult> Cadences([FromQuery] ReportQuery q)
    {
        var (filter, page) = await BuildAsync(q, "cadences");
        return View(new ReportCadencesViewModel { Page = page, Rows = await reports.CadencesAsync(filter) });
    }

    public async Task<IActionResult> Cadence(Guid id, [FromQuery] ReportQuery q)
    {
        var cadence = await db.Cadences.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
        if (cadence is null) return NotFound();
        var (filter, page) = await BuildAsync(q, "cadences");
        var summary = (await reports.CadencesAsync(filter)).FirstOrDefault(c => c.CadenceId == id);
        return View(new ReportCadenceViewModel
        {
            Page = page,
            Cadence = cadence,
            Summary = summary,
            Steps = await reports.CadenceStepsAsync(id, filter),
        });
    }

    /// <summary>CSV download of a report table: reps, daily, cadences or steps (with id).</summary>
    public async Task<IActionResult> Export(string table, Guid? id, [FromQuery] ReportQuery q)
    {
        var (filter, page) = await BuildAsync(q, "overview");
        var csv = new StringBuilder();
        var names = await users.AllAsync();

        switch (table)
        {
            case "reps":
                csv.AppendLine("Rep,Emails sent,Replies,Reply rate,Bounced,Calls,Connected,Connect rate,Talk time (min),LinkedIn,Tasks,Meetings,Steps done,Steps skipped,Overdue now");
                foreach (var r in (await reports.OverviewAsync(filter)).Reps)
                {
                    var t = r.Totals;
                    Row(csv, names.TryGetValue(r.UserId, out var n) ? n.Name : "Former user", t.EmailsSent, t.EmailsReplied, Pct(t.ReplyRate), t.EmailsBounced,
                        t.Calls, t.CallsConnected, Pct(t.ConnectRate), Math.Round(t.TalkSeconds / 60.0, 1), t.LinkedIn, t.Tasks, t.Meetings,
                        t.StepsCompleted, t.StepsSkipped, r.OverdueSteps);
                }
                break;
            case "daily":
                csv.AppendLine("Date,Emails,Calls,LinkedIn,Tasks,Total");
                foreach (var d in (await reports.OverviewAsync(filter)).Daily)
                {
                    Row(csv, d.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), d.Emails, d.Calls, d.LinkedIn, d.Tasks, d.Total);
                }
                break;
            case "cadences":
                csv.AppendLine("Cadence,Status,Added,In cadence now,Finished,Removed,Emails sent,Replies,Reply rate,Calls,Connected,Connect rate,Steps done,Steps skipped");
                foreach (var c in await reports.CadencesAsync(filter))
                {
                    var t = c.Totals;
                    Row(csv, c.Name, c.Status, c.Added, c.InCadenceNow, c.Finished, c.Removed, t.EmailsSent, t.EmailsReplied, Pct(t.ReplyRate),
                        t.Calls, t.CallsConnected, Pct(t.ConnectRate), t.StepsCompleted, t.StepsSkipped);
                }
                break;
            case "steps" when id is { } cadenceId:
                csv.AppendLine("Step,Type,Name,Done,Skipped,Results,Emails sent,Replies,Reply rate");
                foreach (var s in await reports.CadenceStepsAsync(cadenceId, filter))
                {
                    Row(csv, s.Order, s.Type.Label(), s.Name, s.Completed, s.Skipped,
                        string.Join("; ", s.Outcomes.Select(o => $"{CadenceHub.Infrastructure.Cadences.CadenceEngine.Describe(o.Key)} {o.Value}")),
                        s.EmailsSent, s.EmailsReplied, Pct(s.ReplyRate));
                }
                break;
            default:
                return NotFound();
        }

        var name = $"cadencehub-{table}-{filter.FromDate:yyyyMMdd}-{filter.ToDate:yyyyMMdd}.csv";
        // BOM so Excel opens UTF-8 names correctly.
        return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray(), "text/csv", name);
    }

    private async Task<(ReportFilter, ReportPageInfo)> BuildAsync(ReportQuery q, string tab)
    {
        ViewData["ActiveNav"] = "reports";
        var tz = User.TimeZone();
        var today = DateOnly.FromDateTime(User.ToLocal(clock.UtcNow));
        var (from, to, range) = q.Range switch
        {
            "7d" => (today.AddDays(-6), today, "7d"),
            "90d" => (today.AddDays(-89), today, "90d"),
            "month" => (new DateOnly(today.Year, today.Month, 1), today, "month"),
            "lastmonth" => (new DateOnly(today.Year, today.Month, 1).AddMonths(-1), new DateOnly(today.Year, today.Month, 1).AddDays(-1), "lastmonth"),
            "custom" when q.From is { } f && q.To is { } t && f <= t => (f, t, "custom"),
            _ => (today.AddDays(-29), today, "30d"),
        };
        if (to.DayNumber - from.DayNumber > 366) from = to.AddDays(-366);

        Guid? rep = SeesEveryone ? q.Rep : UserId;
        var page = new ReportPageInfo
        {
            Tab = tab,
            Range = range,
            From = from,
            To = to,
            Rep = rep,
            CanPickRep = SeesEveryone,
            Reps = SeesEveryone ? await users.OptionsAsync(rep) : [],
            RepName = rep is { } r ? await users.NameAsync(r) : null,
        };
        return (new ReportFilter(from, to, tz, rep), page);
    }

    public static string Pct(double? rate) => rate is { } r ? (r * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%" : "";

    private static void Row(StringBuilder csv, params object?[] values) =>
        csv.AppendLine(string.Join(",", values.Select(v =>
        {
            var s = Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
            // Quote, and defuse formula injection for spreadsheet apps.
            if (s.Length > 0 && "=+-@".Contains(s[0]) && !double.TryParse(s, CultureInfo.InvariantCulture, out _)) s = "'" + s;
            return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 || s.StartsWith('\'') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        })));
}

public class ReportQuery
{
    public string? Range { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public Guid? Rep { get; set; }
}

public class ReportPageInfo
{
    public string Tab { get; init; } = "overview";
    public string Range { get; init; } = "30d";
    public DateOnly From { get; init; }
    public DateOnly To { get; init; }
    public Guid? Rep { get; init; }
    public bool CanPickRep { get; init; }
    public List<SelectListItem> Reps { get; init; } = [];
    public string? RepName { get; init; }

    public string Query => $"range={Range}" + (Range == "custom" ? $"&from={From:yyyy-MM-dd}&to={To:yyyy-MM-dd}" : "") + (CanPickRep && Rep is { } r ? $"&rep={r}" : "");
    public string Period => From == To ? From.ToString("d MMM yyyy") : From.Year == To.Year ? $"{From:d MMM} – {To:d MMM yyyy}" : $"{From:d MMM yyyy} – {To:d MMM yyyy}";
    public string Who => RepName ?? "Everyone";
}

public static class ReportFormat
{
    public static string Pct(double? rate) => rate is { } r ? (r * 100).ToString("0", CultureInfo.InvariantCulture) + "%" : "–";
    public static string Talk(int seconds) => CallService.FormatDuration(seconds);
}
