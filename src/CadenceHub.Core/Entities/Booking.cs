using CadenceHub.Core.Common;

namespace CadenceHub.Core.Entities;

/// <summary>
/// A rep's public booking page (/book/{Slug}). Prospects pick a free time from the rep's
/// Outlook calendar; the meeting is created in Outlook and logged on the prospect's timeline.
/// Times are in the rep's own time zone.
/// </summary>
public class BookingPage : BaseEntity
{
    public Guid OwnerId { get; set; }

    /// <summary>The part of the link after /book/, e.g. "priya-sharma". Lower-case letters, digits and dashes.</summary>
    public string Slug { get; set; } = string.Empty;

    public string Title { get; set; } = "Intro call";
    public string? Description { get; set; }

    /// <summary>Where the meeting happens, e.g. "Microsoft Teams (link follows)" or "Phone call". Shown on the invite.</summary>
    public string? Location { get; set; }

    public int DurationMinutes { get; set; } = 30;

    /// <summary>Days the rep takes meetings: bit (1 &lt;&lt; DayOfWeek). Monday to Friday by default.</summary>
    public int Days { get; set; } = WeekdaysMask;

    /// <summary>First and last bookable minute of the day, in the rep's time zone (540 = 09:00).</summary>
    public int StartMinute { get; set; } = 9 * 60;
    public int EndMinute { get; set; } = 17 * 60;

    /// <summary>Free time kept before and after every meeting.</summary>
    public int BufferMinutes { get; set; }

    /// <summary>Nobody can book less than this many hours ahead.</summary>
    public int MinNoticeHours { get; set; } = 4;

    /// <summary>How many days ahead people can book.</summary>
    public int DaysAhead { get; set; } = 14;

    public bool IsActive { get; set; } = true;

    public const int WeekdaysMask = (1 << (int)DayOfWeek.Monday) | (1 << (int)DayOfWeek.Tuesday) | (1 << (int)DayOfWeek.Wednesday)
                                    | (1 << (int)DayOfWeek.Thursday) | (1 << (int)DayOfWeek.Friday);

    public bool TakesMeetingsOn(DayOfWeek day) => (Days & (1 << (int)day)) != 0;
}

public enum MeetingStatus
{
    Booked = 0,
    Cancelled = 1,
}

/// <summary>A meeting someone booked on a <see cref="BookingPage"/>.</summary>
public class Meeting : BaseEntity
{
    public Guid BookingPageId { get; set; }
    public BookingPage? BookingPage { get; set; }

    /// <summary>The rep the meeting is with.</summary>
    public Guid OwnerId { get; set; }

    public string Title { get; set; } = string.Empty;
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public MeetingStatus Status { get; set; } = MeetingStatus.Booked;

    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? Company { get; set; }
    public string? Notes { get; set; }

    /// <summary>The time zone the person booked in, to show their confirmation in their own time.</summary>
    public string? TimeZoneId { get; set; }

    public Guid? LeadId { get; set; }
    public Guid? ContactId { get; set; }

    /// <summary>The "Meeting" entry on the prospect's timeline.</summary>
    public Guid? ActivityId { get; set; }

    /// <summary>The Outlook event id, to cancel it.</summary>
    public string? ProviderEventId { get; set; }

    /// <summary>Secret part of the link the person uses to see or cancel their booking.</summary>
    public string ManageToken { get; set; } = string.Empty;

    public DateTime? CancelledAtUtc { get; set; }
    public string? CancelReason { get; set; }
}
