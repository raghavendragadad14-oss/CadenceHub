using System.ComponentModel.DataAnnotations;
using CadenceHub.Core.Entities;

namespace CadenceHub.Web.Models;

public class BookingSettingsForm
{
    [Required, StringLength(50), Display(Name = "Link")]
    public string Slug { get; set; } = "";

    [Required, StringLength(100), Display(Name = "Meeting name")]
    public string Title { get; set; } = "";

    [StringLength(1000), Display(Name = "Description")]
    public string? Description { get; set; }

    [StringLength(200), Display(Name = "Where")]
    public string? Location { get; set; }

    [Display(Name = "Length")]
    public int DurationMinutes { get; set; } = 30;

    public List<DayOfWeek> Days { get; set; } = [];

    [Required, RegularExpression(@"^([01]\d|2[0-3]):[0-5]\d$", ErrorMessage = "Use a time like 09:00."), Display(Name = "From")]
    public string StartTime { get; set; } = "09:00";

    [Required, RegularExpression(@"^([01]\d|2[0-3]):[0-5]\d$|^24:00$", ErrorMessage = "Use a time like 17:30."), Display(Name = "To")]
    public string EndTime { get; set; } = "17:00";

    [Range(0, 60), Display(Name = "Gap between meetings")]
    public int BufferMinutes { get; set; }

    [Range(0, 72), Display(Name = "Minimum notice")]
    public int MinNoticeHours { get; set; } = 4;

    [Range(1, 60), Display(Name = "Bookable up to")]
    public int DaysAhead { get; set; } = 14;

    [Display(Name = "Taking bookings")]
    public bool IsActive { get; set; } = true;

    public static BookingSettingsForm From(BookingPage p) => new()
    {
        Slug = p.Slug, Title = p.Title, Description = p.Description, Location = p.Location, DurationMinutes = p.DurationMinutes,
        Days = Enum.GetValues<DayOfWeek>().Where(p.TakesMeetingsOn).ToList(),
        StartTime = Hhmm(p.StartMinute), EndTime = Hhmm(p.EndMinute),
        BufferMinutes = p.BufferMinutes, MinNoticeHours = p.MinNoticeHours, DaysAhead = p.DaysAhead, IsActive = p.IsActive,
    };

    public static string Hhmm(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

    public static int Minutes(string hhmm) => int.Parse(hhmm[..2]) * 60 + int.Parse(hhmm[3..]);
}

public record MeetingRow(Guid Id, DateTime StartLocal, DateTime EndLocal, string Name, string Email, string? Company, MeetingStatus Status, string? ProspectUrl);

public class BookingIndexViewModel
{
    public required BookingSettingsForm Form { get; init; }
    public required string Link { get; init; }
    public required bool IsActive { get; init; }

    /// <summary>"connected", "test", "reconnect" or "none".</summary>
    public required string Calendar { get; init; }

    public required string TimeZoneName { get; init; }
    public required List<MeetingRow> Upcoming { get; init; }
}

// ---- Public booking pages ----

public record BookingDayOption(DateOnly Date, int Count);

public class PublicBookingViewModel
{
    public required string Slug { get; init; }
    public required string Title { get; init; }
    public string? Description { get; init; }
    public string? Location { get; init; }
    public required int DurationMinutes { get; init; }
    public required string OwnerName { get; init; }
    public required bool Open { get; init; }
    public string? ClosedReason { get; init; }
    public required string TimeZoneId { get; init; }
    public required List<BookingDayOption> Days { get; init; }
    public DateOnly? SelectedDay { get; init; }

    /// <summary>Times on the selected day, in the visitor's time zone, with the UTC start to book.</summary>
    public required List<(DateTime Local, DateTime StartUtc)> Times { get; init; }
}

public class BookingDetailsForm
{
    [Required(ErrorMessage = "Enter your name."), StringLength(200), Display(Name = "Your name")]
    public string Name { get; set; } = "";

    [Required(ErrorMessage = "Enter your email."), EmailAddress(ErrorMessage = "Enter a valid email address."), StringLength(256), Display(Name = "Work email")]
    public string Email { get; set; } = "";

    [StringLength(200), Display(Name = "Company")]
    public string? Company { get; set; }

    [StringLength(2000), Display(Name = "Anything you'd like to cover?")]
    public string? Notes { get; set; }

    public DateTime StartUtc { get; set; }
    public string? Tz { get; set; }
}

public class BookingDetailsViewModel
{
    public required PublicBookingViewModel Page { get; init; }
    public required DateTime StartLocal { get; init; }
    public required BookingDetailsForm Form { get; init; }
}

public class BookedViewModel
{
    public required string Token { get; init; }
    public required string Title { get; init; }
    public required string OwnerName { get; init; }
    public string? Location { get; init; }
    public required DateTime StartLocal { get; init; }
    public required DateTime EndLocal { get; init; }
    public required string TimeZoneId { get; init; }
    public required string Email { get; init; }
    public required MeetingStatus Status { get; init; }
    public required bool CanCancel { get; init; }
    public required bool JustBooked { get; init; }
    public required string Slug { get; init; }
}
