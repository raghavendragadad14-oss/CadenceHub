using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Booking;
using CadenceHub.Infrastructure.Email;
using CadenceHub.Web.Infrastructure;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

/// <summary>A rep's own booking page: the link to share, when they take meetings, and what's booked.</summary>
public class BookingController(BookingService booking, EmailService email, CadenceHub.Infrastructure.Data.AppDbContext db) : AppController
{
    public async Task<IActionResult> Index() => View(await BuildAsync(null));

    [HttpPost]
    public async Task<IActionResult> Index(BookingSettingsForm form)
    {
        if (form.Days.Count == 0) ModelState.AddModelError(nameof(form.Days), "Pick at least one day.");
        if (ModelState.IsValid && BookingSettingsForm.Minutes(form.EndTime) <= BookingSettingsForm.Minutes(form.StartTime))
        {
            ModelState.AddModelError(nameof(form.EndTime), "The day must end after it starts.");
        }

        if (!ModelState.IsValid) return View(await BuildAsync(form));

        var saved = await TryRunAsync(async () =>
        {
            await booking.SavePageAsync(UserId, new BookingPageInput(
                form.Slug, form.Title, form.Description, form.Location, form.DurationMinutes,
                form.Days.Aggregate(0, (mask, d) => mask | (1 << (int)d)),
                BookingSettingsForm.Minutes(form.StartTime), BookingSettingsForm.Minutes(form.EndTime),
                form.BufferMinutes, form.MinNoticeHours, form.DaysAhead, form.IsActive));
            Success("Booking page saved.");
        });
        return saved ? RedirectToAction(nameof(Index)) : View(await BuildAsync(form));
    }

    [HttpPost]
    public async Task<IActionResult> Cancel(Guid id, string? reason)
    {
        var meeting = await db.Meetings.FirstOrDefaultAsync(m => m.Id == id && m.OwnerId == UserId);
        if (meeting is null) return NotFound();
        await TryRunAsync(async () =>
        {
            await booking.CancelAsync(meeting, reason, byRep: true);
            Success($"Meeting with {meeting.Name} cancelled. They've been told by email.");
        });
        return RedirectToAction(nameof(Index));
    }

    private async Task<BookingIndexViewModel> BuildAsync(BookingSettingsForm? form)
    {
        ViewData["Title"] = "My booking page";
        var page = await booking.GetOrCreatePageAsync(UserId);
        var mailbox = await email.GetMailboxAsync(UserId);
        var calendar = mailbox switch
        {
            null or { Status: MailboxStatus.Disconnected } => "none",
            { Status: MailboxStatus.NeedsReconnect } => "reconnect",
            { Provider: MailProviderKind.TestMailbox } => "test",
            _ => "connected",
        };
        var upcoming = (await booking.UpcomingAsync(UserId)).Select(m => new MeetingRow(
            m.Id, User.ToLocal(m.StartUtc), User.ToLocal(m.EndUtc), m.Name, m.Email, m.Company, m.Status,
            m.LeadId is { } l ? $"/Leads/Details/{l}" : m.ContactId is { } c ? $"/Contacts/Details/{c}" : null)).ToList();
        return new BookingIndexViewModel
        {
            Form = form ?? BookingSettingsForm.From(page),
            Link = booking.LinkFor(page),
            IsActive = page.IsActive,
            Calendar = calendar,
            TimeZoneName = TimeZones.Name(User.TimeZone().Id),
            Upcoming = upcoming,
        };
    }
}
