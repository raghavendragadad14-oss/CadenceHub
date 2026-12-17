using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Web.Infrastructure;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

public record HomeViewModel(
    string FirstName, DateTime NowLocal, int DueNow, int Overdue, int EmailsThisWeek, int CallsThisWeek,
    int MeetingsThisWeek, int ProspectCount, int ActiveCadences, Guid? FirstTaskId, int RepliesThisWeek = 0);

public class HomeController(AppDbContext db, IClock clock) : Controller
{
    public async Task<IActionResult> Index()
    {
        ViewData["ActiveNav"] = "home";
        var me = User.Id();
        var nowUtc = clock.UtcNow;
        var nowLocal = User.ToLocal(nowUtc);
        var endOfTodayUtc = User.EndOfTodayUtc(nowUtc);
        var startOfTodayUtc = User.LocalToUtc(nowLocal.Date);
        // Week starts on Monday in the user's time zone.
        var weekStartUtc = User.LocalToUtc(nowLocal.Date.AddDays(-(((int)nowLocal.DayOfWeek + 6) % 7)));

        var due = db.StepTasks.Where(t => t.AssignedToId == me && t.Status == StepTaskStatus.Open && t.Type != StepType.Wait
                                          && t.Enrollment!.Status == EnrollmentStatus.Active && t.Enrollment.Cadence!.Status == CadenceStatus.Active
                                          && t.DueAtUtc <= endOfTodayUtc);
        var mineThisWeek = db.Activities.Where(a => a.OwnerId == me && a.OccurredAtUtc >= weekStartUtc && a.Status == ActivityStatus.Completed);

        return View(new HomeViewModel(
            User.FirstName(),
            nowLocal,
            await due.CountAsync(),
            await due.CountAsync(t => t.DueAtUtc < startOfTodayUtc),
            await mineThisWeek.CountAsync(a => a.Type == ActivityType.Email),
            await mineThisWeek.CountAsync(a => a.Type == ActivityType.Call),
            await db.Activities.CountAsync(a => a.OwnerId == me && a.Type == ActivityType.Event && a.CreatedAtUtc >= weekStartUtc),
            await db.Leads.CountAsync() + await db.Contacts.CountAsync(),
            await db.Cadences.CountAsync(c => c.Status == CadenceStatus.Active),
            await due.OrderBy(t => t.Step!.Priority == StepPriority.High ? 0 : 1).ThenBy(t => t.DueAtUtc).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(),
            await db.EmailMessages.CountAsync(e => e.UserId == me && e.Direction == EmailDirection.Inbound && e.Status == EmailStatus.Received
                                                   && e.SentAtUtc >= weekStartUtc && !e.Subject.StartsWith("Undeliverable"))));
    }

    [AllowAnonymous]
    [IgnoreAntiforgeryToken]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error() =>
        View(new ErrorViewModel { RequestId = System.Diagnostics.Activity.Current?.Id ?? HttpContext.TraceIdentifier });

    [AllowAnonymous]
    [IgnoreAntiforgeryToken]
    [Route("Home/StatusCode")]
    public new IActionResult StatusCode(int code)
    {
        Response.StatusCode = code;
        ViewData["Code"] = code;
        return View("StatusCode");
    }
}
