using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Booking;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CadenceHub.Web.Controllers;

/// <summary>
/// The public side of booking pages: anyone with the link picks a time, books, and can cancel
/// with the private link in their confirmation. No sign-in.
/// </summary>
[AllowAnonymous]
[Route("book")]
public class BookController(BookingService booking, CadenceHub.Core.Abstractions.IClock clock) : Controller
{
    [HttpGet("{slug}")]
    public async Task<IActionResult> Index(string slug, string? day, string? tz)
    {
        var vm = await BuildAsync(slug, day, tz);
        return vm is null ? NotFound() : View(vm);
    }

    [HttpGet("{slug}/details")]
    public async Task<IActionResult> Details(string slug, DateTime start, string? tz)
    {
        var page = await BuildAsync(slug, null, tz);
        if (page is null) return NotFound();
        var startUtc = DateTime.SpecifyKind(start, DateTimeKind.Utc);
        if (!page.Open) return View(nameof(Index), page);
        return View(new BookingDetailsViewModel
        {
            Page = page,
            StartLocal = TimeZoneInfo.ConvertTimeFromUtc(startUtc, BookingService.ZoneOf(page.TimeZoneId)),
            Form = new BookingDetailsForm { StartUtc = startUtc, Tz = page.TimeZoneId },
        });
    }

    [HttpPost("{slug}"), EnableRateLimiting("public-booking")]
    public async Task<IActionResult> Book(string slug, BookingDetailsForm form)
    {
        var page = await BuildAsync(slug, null, form.Tz);
        if (page is null) return NotFound();
        var startUtc = DateTime.SpecifyKind(form.StartUtc, DateTimeKind.Utc);
        if (ModelState.IsValid)
        {
            try
            {
                var meeting = await booking.BookAsync(new BookingRequest(slug, startUtc, form.Name, form.Email, form.Company, form.Notes, page.TimeZoneId));
                return Redirect($"/book/m/{meeting.ManageToken}?new=true");
            }
            catch (BusinessRuleException ex)
            {
                ModelState.AddModelError("", ex.Message);
            }
        }

        return View(nameof(Details), new BookingDetailsViewModel
        {
            Page = page,
            StartLocal = TimeZoneInfo.ConvertTimeFromUtc(startUtc, BookingService.ZoneOf(page.TimeZoneId)),
            Form = form,
        });
    }

    [HttpGet("m/{token}")]
    public async Task<IActionResult> Booked(string token, bool @new = false)
    {
        var meeting = await booking.FindByTokenAsync(token);
        if (meeting is null) return NotFound();
        Response.Headers.CacheControl = "no-store";
        return View(await BookedViewAsync(meeting, @new));
    }

    [HttpPost("m/{token}/cancel"), EnableRateLimiting("public-booking")]
    public async Task<IActionResult> Cancel(string token, string? reason)
    {
        var meeting = await booking.FindByTokenAsync(token);
        if (meeting is null) return NotFound();
        try
        {
            await booking.CancelAsync(meeting, reason, byRep: false);
        }
        catch (BusinessRuleException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return Redirect($"/book/m/{token}");
    }

    private async Task<BookedViewModel> BookedViewAsync(Meeting meeting, bool justBooked)
    {
        var page = meeting.BookingPage!;
        var availability = await booking.GetAvailabilityAsync(page);
        var zoneId = meeting.TimeZoneId ?? availability.OwnerTimeZoneId;
        var zone = BookingService.ZoneOf(zoneId);
        return new BookedViewModel
        {
            Token = meeting.ManageToken,
            Title = page.Title,
            OwnerName = availability.OwnerName,
            Location = page.Location,
            StartLocal = TimeZoneInfo.ConvertTimeFromUtc(meeting.StartUtc, zone),
            EndLocal = TimeZoneInfo.ConvertTimeFromUtc(meeting.EndUtc, zone),
            TimeZoneId = zoneId,
            Email = meeting.Email,
            Status = meeting.Status,
            CanCancel = meeting.Status == MeetingStatus.Booked && meeting.StartUtc > clock.UtcNow,
            JustBooked = justBooked && meeting.Status == MeetingStatus.Booked,
            Slug = page.Slug,
        };
    }

    private async Task<PublicBookingViewModel?> BuildAsync(string slug, string? day, string? tz)
    {
        var page = await booking.FindPageAsync(slug);
        if (page is null) return null;
        var availability = await booking.GetAvailabilityAsync(page);
        var zoneId = CadenceHub.Web.Infrastructure.TimeZones.Canonical(
            tz is not null && TimeZoneInfo.TryFindSystemTimeZoneById(tz, out _) ? tz : availability.OwnerTimeZoneId);
        var zone = BookingService.ZoneOf(zoneId);

        var local = availability.Slots.Select(s => (Local: TimeZoneInfo.ConvertTimeFromUtc(s.StartUtc, zone), s.StartUtc)).ToList();
        var days = local.GroupBy(s => DateOnly.FromDateTime(s.Local)).Select(g => new BookingDayOption(g.Key, g.Count())).ToList();
        DateOnly? selected = DateOnly.TryParse(day, System.Globalization.CultureInfo.InvariantCulture, out var d) && days.Any(x => x.Date == d)
            ? d
            : days.FirstOrDefault()?.Date;

        return new PublicBookingViewModel
        {
            Slug = page.Slug,
            Title = page.Title,
            Description = page.Description,
            Location = page.Location,
            DurationMinutes = page.DurationMinutes,
            OwnerName = availability.OwnerName,
            Open = availability.Open,
            ClosedReason = availability.Reason,
            TimeZoneId = zoneId,
            Days = days,
            SelectedDay = selected,
            Times = selected is null ? [] : local.Where(s => DateOnly.FromDateTime(s.Local) == selected).ToList(),
        };
    }
}
