using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure;
using CadenceHub.Infrastructure.Booking;
using CadenceHub.Infrastructure.Email;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace CadenceHub.Tests;

public class BookingServiceTests : IDisposable
{
    private readonly EmailTestDb _t = new();
    private readonly BookingService _booking;

    public BookingServiceTests()
    {
        var url = new AppUrl(new ConfigurationBuilder().Build());
        url.Observe("https://hub.example");
        _booking = new BookingService(_t.T.Db, [_t.Outlook, new TestMailProvider()], _t.T.Engine, url, _t.T.Clock, NullLogger<BookingService>.Instance);
    }

    public void Dispose() => _t.Dispose();

    // The rep is in India (UTC+5:30). TestDb.Monday is Monday 14 Dec 2026, 09:00 UTC = 14:30 IST.
    private static DateTime Ist(int day, int hour, int minute = 0) =>
        new DateTime(2026, 12, day, hour, minute, 0, DateTimeKind.Utc).AddMinutes(-330);

    private async Task<BookingPage> PageAsync(int daysAhead = 7)
    {
        var page = await _booking.GetOrCreatePageAsync(_t.T.UserId);
        page.DaysAhead = daysAhead;
        await _t.T.Db.SaveChangesAsync();
        return page;
    }

    [Fact]
    public async Task Slots_follow_working_hours_in_the_reps_time_zone_and_minimum_notice()
    {
        _t.ConnectOutlook();
        var page = await PageAsync();
        Assert.Equal("ravi-kumar", page.Slug);

        var a = await _booking.GetAvailabilityAsync(page);

        Assert.True(a.Open);
        // Monday is past 13:00 IST minus 4 hours' notice; Tuesday to Friday have 16 half-hour slots each.
        Assert.Equal(64, a.Slots.Count);
        Assert.Equal(Ist(15, 9), a.Slots[0].StartUtc);
        Assert.Equal(Ist(18, 16, 30), a.Slots[^1].StartUtc);
        Assert.DoesNotContain(a.Slots, s => s.StartUtc.AddMinutes(330).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
    }

    [Fact]
    public async Task Busy_calendar_times_and_buffers_hide_slots()
    {
        _t.ConnectOutlook();
        var page = await PageAsync();
        _t.Outlook.Busy.Add(new BusyTime(Ist(15, 9, 30), Ist(15, 10, 30)));

        var starts = (await _booking.GetAvailabilityAsync(page)).Slots.Select(s => s.StartUtc).ToList();
        Assert.Contains(Ist(15, 9), starts);
        Assert.DoesNotContain(Ist(15, 9, 30), starts);
        Assert.DoesNotContain(Ist(15, 10), starts);
        Assert.Contains(Ist(15, 10, 30), starts);

        page.BufferMinutes = 15;
        await _t.T.Db.SaveChangesAsync();
        starts = (await _booking.GetAvailabilityAsync(page)).Slots.Select(s => s.StartUtc).ToList();
        Assert.DoesNotContain(Ist(15, 9), starts);
        Assert.DoesNotContain(Ist(15, 10, 30), starts);
        Assert.Contains(Ist(15, 11), starts);
    }

    [Fact]
    public async Task Booking_invites_the_person_logs_the_meeting_and_ends_their_cadence()
    {
        _t.ConnectOutlook();
        var (lead, enrollment) = _t.EnrolledLead(autoSend: false, email: "priya@nexa.com");
        var page = await PageAsync();

        var meeting = await _booking.BookAsync(new BookingRequest(page.Slug, Ist(15, 11), "Priya Sharma", "Priya@Nexa.com ", "Nexa", "Pricing", "Europe/London"));

        var invite = Assert.Single(_t.Outlook.Events);
        Assert.Equal("priya@nexa.com", invite.AttendeeAddress);
        Assert.Equal(Ist(15, 11), invite.StartUtc);
        Assert.Equal(Ist(15, 11, 30), invite.EndUtc);
        Assert.Contains("https://hub.example/book/m/" + meeting.ManageToken, invite.Body);
        Assert.Equal("event-1", meeting.ProviderEventId);
        Assert.Equal(lead.Id, meeting.LeadId);
        Assert.Equal("Europe/London", meeting.TimeZoneId);

        var activity = await _t.T.Db.Activities.SingleAsync(a => a.Id == meeting.ActivityId);
        Assert.Equal(ActivityType.Event, activity.Type);
        Assert.Equal(ActivityStatus.Open, activity.Status);
        Assert.Equal(lead.Id, activity.LeadId);

        await _t.T.Db.Entry(enrollment).ReloadAsync();
        Assert.Equal(EnrollmentStatus.Completed, enrollment.Status);
        Assert.Equal("Booked a meeting", enrollment.EndReason);

        // The time is gone, so a second booking for it is refused.
        Assert.DoesNotContain((await _booking.GetAvailabilityAsync(page)).Slots, s => s.StartUtc == Ist(15, 11));
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            _booking.BookAsync(new BookingRequest(page.Slug, Ist(15, 11), "Someone Else", "else@corp.com", null, null, null)));
    }

    [Fact]
    public async Task New_people_become_leads_and_bad_input_is_refused()
    {
        _t.ConnectOutlook();
        var page = await PageAsync();

        var meeting = await _booking.BookAsync(new BookingRequest(page.Slug, Ist(16, 9), "Asha Rao", "asha@nimbus-labs.com", null, null, null));

        var lead = await _t.T.Db.Leads.SingleAsync(l => l.Id == meeting.LeadId);
        Assert.Equal(("Asha", "Rao", "Nimbus Labs", "Booking page"), (lead.FirstName, lead.LastName, lead.Company, lead.LeadSource));
        Assert.Equal(_t.T.UserId, lead.OwnerId);

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            _booking.BookAsync(new BookingRequest(page.Slug, Ist(16, 10), "No Email", "not-an-email", null, null, null)));
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            _booking.BookAsync(new BookingRequest(page.Slug, Ist(16, 10, 15), "Odd Time", "odd@corp.com", null, null, null)));
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            _booking.BookAsync(new BookingRequest("no-such-page", Ist(16, 10), "X", "x@corp.com", null, null, null)));
    }

    [Fact]
    public async Task Cancelling_tells_outlook_updates_the_timeline_and_frees_the_time()
    {
        _t.ConnectOutlook();
        var page = await PageAsync();
        var meeting = await _booking.BookAsync(new BookingRequest(page.Slug, Ist(17, 9), "Asha Rao", "asha@nimbus.com", null, null, null));

        await _booking.CancelAsync((await _booking.FindByTokenAsync(meeting.ManageToken))!, "Moved to next week", byRep: false);

        Assert.Equal(["event-1"], _t.Outlook.Cancelled);
        var saved = await _t.T.Db.Meetings.SingleAsync(m => m.Id == meeting.Id);
        Assert.Equal(MeetingStatus.Cancelled, saved.Status);
        var activity = await _t.T.Db.Activities.SingleAsync(a => a.Id == meeting.ActivityId);
        Assert.StartsWith("Meeting cancelled", activity.Subject);
        Assert.Contains("Moved to next week", activity.Body);
        Assert.Contains((await _booking.GetAvailabilityAsync(page)).Slots, s => s.StartUtc == Ist(17, 9));
    }

    [Fact]
    public async Task Pages_close_without_a_working_calendar()
    {
        var page = await PageAsync();
        var none = await _booking.GetAvailabilityAsync(page);
        Assert.False(none.Open);
        Assert.Contains("isn't connected", none.Reason);

        var mailbox = _t.ConnectOutlook();
        _t.Outlook.FailWith = new MailProviderException("expired", needsReconnect: true);
        var broken = await _booking.GetAvailabilityAsync(page);
        Assert.False(broken.Open);
        Assert.Equal(MailboxStatus.NeedsReconnect, mailbox.Status);

        page.IsActive = false;
        await _t.T.Db.SaveChangesAsync();
        Assert.Contains("isn't taking bookings", (await _booking.GetAvailabilityAsync(page)).Reason);
    }

    [Fact]
    public async Task Page_settings_are_checked_and_links_are_unique()
    {
        await PageAsync();
        BookingPageInput Input(string slug, int duration = 30, int start = 540, int end = 1020, int days = BookingPage.WeekdaysMask) =>
            new(slug, "Demo", null, null, duration, days, start, end, 0, 4, 14, true);

        var saved = await _booking.SavePageAsync(_t.T.UserId, Input("Ravi K Demo!"));
        Assert.Equal("ravi-k-demo", saved.Slug);

        await Assert.ThrowsAsync<BusinessRuleException>(() => _booking.SavePageAsync(_t.T.UserId, Input("ab")));
        await Assert.ThrowsAsync<BusinessRuleException>(() => _booking.SavePageAsync(_t.T.UserId, Input("ravi", duration: 20)));
        await Assert.ThrowsAsync<BusinessRuleException>(() => _booking.SavePageAsync(_t.T.UserId, Input("ravi", start: 600, end: 610)));
        await Assert.ThrowsAsync<BusinessRuleException>(() => _booking.SavePageAsync(_t.T.UserId, Input("ravi", days: 0)));

        _t.T.Db.BookingPages.Add(new BookingPage { OwnerId = Guid.NewGuid(), Slug = "taken-link" });
        await _t.T.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() => _booking.SavePageAsync(_t.T.UserId, Input("taken-link")));
    }

    [Fact]
    public async Task Emails_can_carry_the_booking_link()
    {
        var (lead, _) = _t.EnrolledLead(autoSend: false);
        Assert.False((await _t.Email.MergeValuesAsync(_t.T.UserId, lead.Id, null)).ContainsKey("Sender.BookingLink"));

        await PageAsync();
        var values = await _t.Email.MergeValuesAsync(_t.T.UserId, lead.Id, null);
        Assert.EndsWith("/book/ravi-kumar", values["Sender.BookingLink"]);
    }

    [Theory]
    [InlineData("asha@nimbus-labs.com", "Nimbus Labs")]
    [InlineData("kitforpharma@outlook.com", "Not given")]
    [InlineData("ravi@gmail.com", "Not given")]
    public void Company_is_guessed_from_work_email_domains(string email, string expected) =>
        Assert.Equal(expected, BookingService.CompanyFromEmail(email));
}

/// <summary>Booking pages and the Outlook add-in through the real app.</summary>
public partial class Phase1FlowTests
{
    [Fact]
    public async Task Prospects_book_and_cancel_on_the_public_page()
    {
        var admin = await SignedInClientAsync();
        await PostAsync(admin, "/Mailbox", "/Mailbox/ConnectTest", new());
        try
        {
            await BookAndCancelAsync(admin);
        }
        finally
        {
            // Other tests expect the admin to start without a mailbox.
            await PostAsync(admin, "/Mailbox", "/Mailbox/Disconnect", new());
        }
    }

    private async Task BookAndCancelAsync(HttpClient admin)
    {
        var settings = await admin.GetStringAsync("/Booking");
        var slug = Regex.Match(settings, @"/book/([a-z0-9-]+)</code>").Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(slug));

        var visitor = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var page = await visitor.GetStringAsync($"/book/{slug}?tz=Asia/Kolkata");
        var details = Regex.Match(page, "href=\"(/book/[^\"]+/details\\?start=[^\"]+)\"").Groups[1].Value.Replace("&amp;", "&");
        Assert.False(string.IsNullOrEmpty(details), "The page should offer times");

        var email = $"visitor.{Guid.NewGuid():N}@acme-health.com";
        var start = Regex.Match(details, "start=([^&]+)").Groups[1].Value;
        var booked = await PostAsync(visitor, details, $"/book/{slug}", new()
        {
            ["Name"] = "Vik Visitor", ["Email"] = email, ["Company"] = "Acme Health", ["StartUtc"] = Uri.UnescapeDataString(start), ["Tz"] = "Asia/Kolkata",
        });
        var manage = booked.Headers.Location!.OriginalString;
        Assert.StartsWith("/book/m/", manage);
        Assert.Contains("An invite is on its way to " + email, await visitor.GetStringAsync(manage));

        var lead = await WithDbAsync(db => db.Leads.SingleAsync(l => l.Email == email));
        Assert.Equal("Acme Health", lead.Company);
        Assert.Contains("Vik Visitor", await admin.GetStringAsync("/Booking"));
        Assert.Contains("Meeting booked", await admin.GetStringAsync($"/Leads/Details/{lead.Id}"));

        await PostAsync(visitor, manage, manage.Split('?')[0] + "/cancel", new() { ["reason"] = "Clash" });
        Assert.Contains("This meeting is cancelled", await visitor.GetStringAsync(manage.Split('?')[0]));

        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync("/book/no-such-page")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync("/book/m/not-a-token")).StatusCode);
    }

    [Fact]
    public async Task The_outlook_add_in_connects_and_looks_people_up()
    {
        var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // Outlook fetches the manifest and the panel without signing in; the panel must be frameable.
        var manifest = XDocument.Parse(await anonymous.GetStringAsync("/addin/manifest.xml"));
        XNamespace ns = "http://schemas.microsoft.com/office/appforoffice/1.1";
        Assert.EndsWith("/addin/taskpane", manifest.Root!.Element(ns + "FormSettings")!.Descendants(ns + "SourceLocation").First().Attribute("DefaultValue")!.Value);
        var pane = await anonymous.GetAsync("/addin/taskpane");
        Assert.Equal(HttpStatusCode.OK, pane.StatusCode);
        Assert.False(pane.Headers.Contains("X-Frame-Options"));
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/addin/icon-80.png")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await anonymous.GetAsync("/addin/connect")).StatusCode);

        // Connecting hands the panel a key that acts as the signed-in user.
        var admin = await SignedInClientAsync();
        string Key(string html) => Regex.Match(html, "const key = \"(chk_[^\"]+)\"").Groups[1].Value;
        var first = Key(await (await PostFormAsync(admin, "/addin/connect", "/addin/connect")).Content.ReadAsStringAsync());
        var second = Key(await (await PostFormAsync(admin, "/addin/connect", "/addin/connect")).Content.ReadAsStringAsync());
        Assert.StartsWith("chk_", first);

        var api = factory.CreateClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", first);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.GetAsync("/api/v1/me")).StatusCode); // replaced by the second
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", second);
        var me = await api.GetFromJsonAsync<JsonElement>("/api/v1/me");
        Assert.Equal(CadenceHubWebFactory.AdminEmail, me.GetProperty("email").GetString());

        var email = $"addin.{Guid.NewGuid():N}@example.com";
        var unknown = await api.GetFromJsonAsync<JsonElement>($"/api/v1/prospects/lookup?email={Uri.EscapeDataString(email)}");
        Assert.False(unknown.GetProperty("found").GetBoolean());

        await api.PostAsJsonAsync("/api/v1/leads", new { firstName = "Add", lastName = "In", company = "Panel Co", email, leadSource = "Outlook add-in" });
        var known = await api.GetFromJsonAsync<JsonElement>($"/api/v1/prospects/lookup?email={Uri.EscapeDataString(email.ToUpperInvariant())}");
        Assert.True(known.GetProperty("found").GetBoolean());
        Assert.Equal("Lead", known.GetProperty("kind").GetString());
        Assert.Equal("Panel Co", known.GetProperty("company").GetString());
        Assert.Contains("/Leads/Details/", known.GetProperty("url").GetString());
        Assert.Equal(JsonValueKind.Null, known.GetProperty("cadence").ValueKind);
    }

    /// <summary>Posts a form and returns the response, whatever it is (the connect page answers 200, not a redirect).</summary>
    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string pageUrl, string postUrl)
    {
        var page = await client.GetAsync(pageUrl);
        Assert.True(page.IsSuccessStatusCode, $"{pageUrl} returned {(int)page.StatusCode}");
        var response = await client.PostAsync(postUrl, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(await page.Content.ReadAsStringAsync()),
        }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response;
    }
}
