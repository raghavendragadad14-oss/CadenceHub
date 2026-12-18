using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Cadences;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Infrastructure.Email;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CadenceHub.Infrastructure.Booking;

public record BookingSlot(DateTime StartUtc, DateTime EndUtc);

/// <summary>What a booking page can offer right now. When <see cref="Open"/> is false, <see cref="Reason"/> says why.</summary>
public record BookingAvailability(bool Open, string? Reason, IReadOnlyList<BookingSlot> Slots, string OwnerName, string OwnerTimeZoneId);

public record BookingRequest(string Slug, DateTime StartUtc, string Name, string Email, string? Company, string? Notes, string? TimeZoneId);

public record BookingPageInput(
    string Slug, string Title, string? Description, string? Location, int DurationMinutes, int Days,
    int StartMinute, int EndMinute, int BufferMinutes, int MinNoticeHours, int DaysAhead, bool IsActive);

/// <summary>
/// Booking pages: which times a rep is free (their working hours minus their Outlook calendar
/// and meetings already booked), booking a time, and cancelling.
/// </summary>
public partial class BookingService(
    AppDbContext db,
    IEnumerable<IMailProvider> providers,
    CadenceEngine engine,
    AppUrl appUrl,
    IClock clock,
    ILogger<BookingService> logger)
{
    public static readonly int[] Durations = [15, 30, 45, 60];

    // ---- The rep's page ----

    /// <summary>The rep's booking page, created with sensible defaults the first time.</summary>
    public async Task<BookingPage> GetOrCreatePageAsync(Guid userId, CancellationToken ct = default)
    {
        if (await db.BookingPages.FirstOrDefaultAsync(p => p.OwnerId == userId, ct) is { } page)
        {
            return page;
        }

        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, ct);
        page = new BookingPage
        {
            OwnerId = userId,
            Slug = await UniqueSlugAsync(Slugify(user.FullName), null, ct),
            Title = "Intro call",
            Location = "Microsoft Teams or phone: details follow",
        };
        db.BookingPages.Add(page);
        await db.SaveChangesAsync(ct);
        return page;
    }

    public async Task<BookingPage> SavePageAsync(Guid userId, BookingPageInput input, CancellationToken ct = default)
    {
        var page = await GetOrCreatePageAsync(userId, ct);
        var slug = Slugify(input.Slug);
        if (slug.Length < 3) throw new BusinessRuleException("The link needs at least 3 letters or digits.");
        if (await db.BookingPages.AnyAsync(p => p.Slug == slug && p.Id != page.Id, ct))
        {
            throw new BusinessRuleException($"The link /book/{slug} is taken. Try another.");
        }

        if (string.IsNullOrWhiteSpace(input.Title)) throw new BusinessRuleException("Give the meeting a name.");
        if (!Durations.Contains(input.DurationMinutes)) throw new BusinessRuleException("Meetings can be 15, 30, 45 or 60 minutes.");
        if (input.Days == 0) throw new BusinessRuleException("Pick at least one day.");
        if (input.StartMinute < 0 || input.EndMinute > 24 * 60 || input.EndMinute - input.StartMinute < input.DurationMinutes)
        {
            throw new BusinessRuleException("The day must end after it starts, with room for at least one meeting.");
        }

        page.Slug = slug;
        page.Title = input.Title.Trim();
        page.Description = Clean(input.Description);
        page.Location = Clean(input.Location);
        page.DurationMinutes = input.DurationMinutes;
        page.Days = input.Days & 0x7F;
        page.StartMinute = input.StartMinute;
        page.EndMinute = input.EndMinute;
        page.BufferMinutes = Math.Clamp(input.BufferMinutes, 0, 60);
        page.MinNoticeHours = Math.Clamp(input.MinNoticeHours, 0, 72);
        page.DaysAhead = Math.Clamp(input.DaysAhead, 1, 60);
        page.IsActive = input.IsActive;
        await db.SaveChangesAsync(ct);
        return page;
    }

    public string LinkFor(BookingPage page) => appUrl.To("/book/" + page.Slug);

    public string ManageLinkFor(Meeting meeting) => appUrl.To("/book/m/" + meeting.ManageToken);

    /// <summary>The rep's booking link for the {Sender.BookingLink} merge field, or null without an active page.</summary>
    public async Task<string?> BookingLinkAsync(Guid userId, CancellationToken ct = default) =>
        await db.BookingPages.AsNoTracking().Where(p => p.OwnerId == userId && p.IsActive).Select(p => p.Slug).FirstOrDefaultAsync(ct)
            is { } slug ? appUrl.To("/book/" + slug) : null;

    public Task<List<Meeting>> UpcomingAsync(Guid userId, CancellationToken ct = default)
    {
        var from = clock.UtcNow.AddHours(-1);
        return db.Meetings.AsNoTracking().Where(m => m.OwnerId == userId && m.EndUtc >= from)
            .OrderBy(m => m.StartUtc).Take(50).ToListAsync(ct);
    }

    // ---- Free times ----

    public Task<BookingPage?> FindPageAsync(string slug, CancellationToken ct = default) =>
        db.BookingPages.AsNoTracking().FirstOrDefaultAsync(p => p.Slug == slug.ToLower(), ct);

    /// <summary>The times someone can book on <paramref name="page"/>, earliest first.</summary>
    public async Task<BookingAvailability> GetAvailabilityAsync(BookingPage page, CancellationToken ct = default)
    {
        var owner = await db.Users.AsNoTracking().FirstAsync(u => u.Id == page.OwnerId, ct);
        BookingAvailability Closed(string reason) => new(false, reason, [], owner.FullName, owner.TimeZoneId);

        if (!page.IsActive || !owner.IsActive) return Closed($"{owner.FirstName} isn't taking bookings on this page at the moment.");
        var mailbox = await ConnectedMailboxAsync(page.OwnerId, ct);
        if (mailbox is null) return Closed($"{owner.FirstName}'s calendar isn't connected yet, so times can't be offered.");

        var candidates = CandidateSlots(page, ZoneOf(owner.TimeZoneId), clock.UtcNow);
        if (candidates.Count == 0) return new(true, null, [], owner.FullName, owner.TimeZoneId);

        var from = candidates[0].StartUtc.AddMinutes(-page.BufferMinutes);
        var to = candidates[^1].EndUtc.AddMinutes(page.BufferMinutes);
        List<BusyTime> busy;
        try
        {
            busy = [.. await Provider(mailbox).GetBusyAsync(mailbox, from, to, ct)];
        }
        catch (MailProviderException ex)
        {
            logger.LogWarning("Couldn't read the calendar for booking page {PageId}: {Reason}", page.Id, ex.Message);
            await FlagAsync(mailbox, ex, ct);
            return Closed($"{owner.FirstName}'s calendar can't be read right now. Please try again later.");
        }

        busy.AddRange(await db.Meetings.AsNoTracking()
            .Where(m => m.OwnerId == page.OwnerId && m.Status == MeetingStatus.Booked && m.EndUtc > from && m.StartUtc < to)
            .Select(m => new BusyTime(m.StartUtc, m.EndUtc)).ToListAsync(ct));

        var buffer = TimeSpan.FromMinutes(page.BufferMinutes);
        var free = candidates.Where(s => !busy.Any(b => b.StartUtc < s.EndUtc + buffer && b.EndUtc > s.StartUtc - buffer)).ToList();
        return new(true, null, free, owner.FullName, owner.TimeZoneId);
    }

    /// <summary>Every slot inside the page's working hours, ignoring the calendar.</summary>
    public static List<BookingSlot> CandidateSlots(BookingPage page, TimeZoneInfo zone, DateTime nowUtc)
    {
        var earliest = nowUtc.AddHours(page.MinNoticeHours);
        var today = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone).Date;
        var step = Math.Min(page.DurationMinutes, 30);
        var slots = new List<BookingSlot>();
        for (var d = 0; d < page.DaysAhead; d++)
        {
            var day = today.AddDays(d);
            if (!page.TakesMeetingsOn(day.DayOfWeek)) continue;
            for (var m = page.StartMinute; m + page.DurationMinutes <= page.EndMinute; m += step)
            {
                var local = DateTime.SpecifyKind(day.AddMinutes(m), DateTimeKind.Unspecified);
                if (zone.IsInvalidTime(local)) continue; // skipped by a clock change
                var start = TimeZoneInfo.ConvertTimeToUtc(local, zone);
                if (start < earliest) continue;
                slots.Add(new BookingSlot(start, start.AddMinutes(page.DurationMinutes)));
            }
        }

        return slots;
    }

    // ---- Booking and cancelling ----

    /// <summary>
    /// Books a time: creates the Outlook event (which invites the person), finds or creates the
    /// lead, logs the meeting on their timeline and ends their cadence.
    /// </summary>
    public async Task<Meeting> BookAsync(BookingRequest req, CancellationToken ct = default)
    {
        var page = await db.BookingPages.FirstOrDefaultAsync(p => p.Slug == req.Slug.ToLower(), ct)
                   ?? throw new BusinessRuleException("This booking page doesn't exist.");
        var name = Clean(req.Name) ?? throw new BusinessRuleException("Enter your name.");
        var email = Clean(req.Email)?.ToLowerInvariant();
        if (email is null || !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email || !email.Contains('.'))
        {
            throw new BusinessRuleException("Enter a valid email address.");
        }

        var availability = await GetAvailabilityAsync(page, ct);
        if (!availability.Open) throw new BusinessRuleException(availability.Reason!);
        var slot = availability.Slots.FirstOrDefault(s => s.StartUtc == DateTime.SpecifyKind(req.StartUtc, DateTimeKind.Utc))
                   ?? throw new BusinessRuleException("Sorry, that time was just taken. Please pick another.");

        var owner = await db.Users.AsNoTracking().FirstAsync(u => u.Id == page.OwnerId, ct);
        var mailbox = (await ConnectedMailboxAsync(page.OwnerId, ct))!;
        var company = Truncate(Clean(req.Company), 200);
        var notes = Truncate(Clean(req.Notes), 2000);
        var meeting = new Meeting
        {
            BookingPageId = page.Id,
            OwnerId = page.OwnerId,
            Title = Truncate($"{page.Title}: {name} and {owner.FullName}", 200)!,
            StartUtc = slot.StartUtc,
            EndUtc = slot.EndUtc,
            Name = Truncate(name, 200)!,
            Email = email,
            Company = company,
            Notes = notes,
            TimeZoneId = req.TimeZoneId is { } tz && TimeZoneInfo.TryFindSystemTimeZoneById(tz, out _) ? tz : null,
            ManageToken = WebEncoders(RandomNumberGenerator.GetBytes(24)),
        };

        var details = new StringBuilder($"Booked by {name} ({email})");
        if (company is not null) details.Append(", ").Append(company);
        details.Append('.');
        if (notes is not null) details.Append("\n\n").Append(notes);

        try
        {
            meeting.ProviderEventId = await Provider(mailbox).CreateEventAsync(mailbox, new OutgoingEvent(
                meeting.Title,
                details + $"\n\nTo cancel, use this link: {ManageLinkFor(meeting)}",
                slot.StartUtc, slot.EndUtc, email, name, page.Location), ct);
        }
        catch (MailProviderException ex)
        {
            logger.LogWarning("Couldn't create the booked event for page {PageId}: {Reason}", page.Id, ex.Message);
            await FlagAsync(mailbox, ex, ct);
            throw new BusinessRuleException($"We couldn't add this to {owner.FirstName}'s calendar. Please try again in a few minutes.");
        }

        var (lead, contact) = await FindOrCreateProspectAsync(email, name, company, page.OwnerId, ct);
        meeting.LeadId = lead?.Id;
        meeting.ContactId = contact?.Id;
        var activity = new Activity
        {
            Type = ActivityType.Event,
            Status = ActivityStatus.Open,
            Subject = Truncate($"Meeting booked: {page.Title}", 300)!,
            Body = details.ToString(),
            OccurredAtUtc = slot.StartUtc,
            DueAtUtc = slot.StartUtc,
            LeadId = lead?.Id,
            ContactId = contact?.Id,
            AccountId = contact?.AccountId,
            OwnerId = page.OwnerId,
        };
        db.Activities.Add(activity);
        meeting.ActivityId = activity.Id;
        db.Meetings.Add(meeting);
        await db.SaveChangesAsync(ct);

        var live = await db.CadenceEnrollments
            .Where(e => (lead != null && e.LeadId == lead.Id) || (contact != null && e.ContactId == contact.Id))
            .Where(e => e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused)
            .Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
        if (live is { } enrollmentId)
        {
            await engine.EndEarlyAsync(enrollmentId, "Booked a meeting", page.OwnerId, ct);
        }

        return meeting;
    }

    public Task<Meeting?> FindByTokenAsync(string token, CancellationToken ct = default) =>
        db.Meetings.Include(m => m.BookingPage).FirstOrDefaultAsync(m => m.ManageToken == token, ct);

    /// <summary>Cancels a booked meeting, tells the person through Outlook and updates the timeline.</summary>
    public async Task CancelAsync(Meeting meeting, string? reason, bool byRep, CancellationToken ct = default)
    {
        if (meeting.Status == MeetingStatus.Cancelled) return;
        if (meeting.StartUtc <= clock.UtcNow) throw new BusinessRuleException("This meeting has already started, so it can't be cancelled here.");

        reason = Truncate(Clean(reason), 500);
        meeting.Status = MeetingStatus.Cancelled;
        meeting.CancelledAtUtc = clock.UtcNow;
        meeting.CancelReason = reason;

        if (meeting.ProviderEventId is { } eventId && await ConnectedMailboxAsync(meeting.OwnerId, ct) is { } mailbox)
        {
            try
            {
                await Provider(mailbox).CancelEventAsync(mailbox, eventId, reason, ct);
            }
            catch (MailProviderException ex)
            {
                // The booking is cancelled anyway; the rep removes the event from Outlook by hand.
                logger.LogWarning("Couldn't cancel Outlook event for meeting {MeetingId}: {Reason}", meeting.Id, ex.Message);
                await FlagAsync(mailbox, ex, ct);
            }
        }

        if (meeting.ActivityId is { } activityId && await db.Activities.FirstOrDefaultAsync(a => a.Id == activityId, ct) is { } activity)
        {
            activity.Status = ActivityStatus.Completed;
            activity.Subject = Truncate("Meeting cancelled: " + activity.Subject.Replace("Meeting booked: ", ""), 300)!;
            activity.Body = (activity.Body + $"\n\nCancelled by {(byRep ? "you" : meeting.Name)}"
                             + (reason is null ? "." : $": {reason}")).Trim();
        }

        await db.SaveChangesAsync(ct);
    }

    // ---- Helpers ----

    private async Task<(Lead? Lead, Contact? Contact)> FindOrCreateProspectAsync(string email, string name, string? company, Guid ownerId, CancellationToken ct)
    {
        if (await db.Contacts.FirstOrDefaultAsync(c => c.Email != null && c.Email.ToLower() == email, ct) is { } contact) return (null, contact);
        if (await db.Leads.FirstOrDefaultAsync(l => l.Email != null && l.Email.ToLower() == email, ct) is { } lead) return (lead, null);

        var parts = name.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        lead = new Lead
        {
            FirstName = parts.Length > 1 ? Truncate(parts[0], 100) : null,
            LastName = Truncate(parts[^1], 100)!,
            Email = email,
            Company = company ?? CompanyFromEmail(email),
            LeadSource = "Booking page",
            OwnerId = ownerId,
        };
        db.Leads.Add(lead);
        return (lead, null);
    }

    /// <summary>"asha@nimbus-labs.com" → "Nimbus Labs"; free-mail addresses give "Not given".</summary>
    public static string CompanyFromEmail(string email)
    {
        var domain = email[(email.IndexOf('@') + 1)..].Split('.')[0];
        string[] freeMail = ["gmail", "outlook", "hotmail", "live", "yahoo", "icloud", "proton", "rediffmail", "aol", "msn"];
        if (domain.Length == 0 || freeMail.Contains(domain)) return "Not given";
        return string.Join(' ', domain.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }

    private Task<MailboxConnection?> ConnectedMailboxAsync(Guid userId, CancellationToken ct) =>
        db.MailboxConnections.FirstOrDefaultAsync(m => m.UserId == userId && m.Status == MailboxStatus.Connected, ct);

    private IMailProvider Provider(MailboxConnection mailbox) =>
        providers.FirstOrDefault(p => p.Kind == mailbox.Provider)
        ?? throw new MailProviderException($"No mail provider for {mailbox.Provider}.");

    private async Task FlagAsync(MailboxConnection mailbox, MailProviderException ex, CancellationToken ct)
    {
        if (!ex.NeedsReconnect) return;
        mailbox.Status = MailboxStatus.NeedsReconnect;
        mailbox.LastError = ex.Message;
        await db.SaveChangesAsync(ct);
    }

    private async Task<string> UniqueSlugAsync(string wanted, Guid? exceptId, CancellationToken ct)
    {
        var slug = wanted.Length >= 3 ? wanted : "meet-" + wanted;
        for (var n = 2; await db.BookingPages.AnyAsync(p => p.Slug == slug && p.Id != exceptId, ct); n++)
        {
            slug = $"{wanted}-{n}";
        }

        return slug;
    }

    public static string Slugify(string? text)
    {
        var slug = SlugPattern().Replace((text ?? "").Trim().ToLowerInvariant(), "-").Trim('-');
        return slug.Length > 50 ? slug[..50].Trim('-') : slug;
    }

    public static TimeZoneInfo ZoneOf(string? id) =>
        id is not null && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : TimeZoneInfo.Utc;

    private static string WebEncoders(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string? Truncate(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex SlugPattern();
}
