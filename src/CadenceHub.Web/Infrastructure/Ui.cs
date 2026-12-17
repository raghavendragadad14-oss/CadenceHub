using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Cadences;

namespace CadenceHub.Web.Infrastructure;

/// <summary>Display text, chip colours and icons for statuses and types.</summary>
public static class Ui
{
    public static string Label(this RuleField f) => f switch
    {
        RuleField.LeadSource => "Lead source",
        RuleField.EmailDomain => "Email domain",
        _ => f.ToString(),
    };

    public static string Label(this RuleOperator o) => o switch
    {
        RuleOperator.IsAnyOf => "is",
        RuleOperator.Contains => "contains",
        RuleOperator.IsBlank => "is blank",
        _ => "is filled in",
    };

    public static string Label(this StepType t) => t switch
    {
        StepType.Email => "Email",
        StepType.Call => "Call",
        StepType.LinkedIn => "LinkedIn",
        StepType.Task => "Task",
        StepType.Wait => "Wait",
        _ => t.ToString(),
    };

    public static string Label(this LinkedInAction a) => a switch
    {
        LinkedInAction.ViewProfile => "View profile",
        LinkedInAction.ConnectionRequest => "Send connection request",
        LinkedInAction.Message => "Send message or InMail",
        LinkedInAction.EngageWithPost => "Engage with a post",
        _ => a.ToString(),
    };

    public static string Label(this TemplateKind k) => k switch
    {
        TemplateKind.Email => "Email template",
        TemplateKind.CallScript => "Call script",
        TemplateKind.LinkedInNote => "LinkedIn note",
        _ => k.ToString(),
    };

    public static string Label(this StepOutcome o) => CadenceEngine.Describe(o);

    public static string Label(this LeadStatus s) => s.ToString();

    public static string Label(this EnrollmentStatus s) => s.ToString();

    public static string Label(this CadenceStatus s) => s.ToString();

    public static string Label(this ImportStatus s) => s switch
    {
        ImportStatus.Uploaded => "Not started",
        ImportStatus.Queued => "Waiting to start",
        ImportStatus.Running => "Importing",
        _ => s.ToString(),
    };

    /// <summary>CSS modifier for status chips: green, amber, grey or blue.</summary>
    public static string ChipClass(this CadenceStatus s) => s switch
    {
        CadenceStatus.Active => "ch-chip-green",
        CadenceStatus.Paused => "ch-chip-amber",
        CadenceStatus.Archived => "ch-chip-grey",
        _ => "ch-chip-grey",
    };

    public static string Label(this EmailStatus s) => s switch
    {
        EmailStatus.Sending => "Sending",
        EmailStatus.Sent => "Sent",
        EmailStatus.Failed => "Failed",
        EmailStatus.Replied => "Replied",
        EmailStatus.Bounced => "Bounced",
        _ => "Received",
    };

    public static string ChipClass(this EmailStatus s) => s switch
    {
        EmailStatus.Replied => "ch-chip-green",
        EmailStatus.Sent or EmailStatus.Received => "",
        EmailStatus.Sending => "ch-chip-amber",
        _ => "ch-chip-red",
    };

    public static string Label(this CallStatus s) => s switch
    {
        CallStatus.CallingRep => "Ringing your phone",
        CallStatus.Ringing => "Ringing",
        CallStatus.InProgress => "On the call",
        CallStatus.Completed => "Completed",
        CallStatus.NoAnswer => "No answer",
        CallStatus.Busy => "Busy",
        CallStatus.RepMissed => "Not connected",
        _ => "Failed",
    };

    public static string ChipClass(this CallStatus s) => s switch
    {
        CallStatus.Completed => "ch-chip-green",
        CallStatus.InProgress or CallStatus.Ringing or CallStatus.CallingRep => "ch-chip-amber",
        CallStatus.Failed => "ch-chip-red",
        _ => "ch-chip-grey",
    };

    public static string ChipClass(this EnrollmentStatus s) => s switch
    {
        EnrollmentStatus.Active => "ch-chip-green",
        EnrollmentStatus.Paused => "ch-chip-amber",
        _ => "ch-chip-grey",
    };

    public static string ChipClass(this LeadStatus s) => s switch
    {
        LeadStatus.Qualified or LeadStatus.Converted => "ch-chip-green",
        LeadStatus.Working => "",
        LeadStatus.Unqualified => "ch-chip-grey",
        _ => "ch-chip-grey",
    };

    public static string ChipClass(this ImportStatus s) => s switch
    {
        ImportStatus.Completed => "ch-chip-green",
        ImportStatus.Failed => "ch-chip-red",
        ImportStatus.Running or ImportStatus.Queued => "ch-chip-amber",
        _ => "ch-chip-grey",
    };

    /// <summary>One- or two-letter badge for timeline items.</summary>
    public static string Badge(this ActivityType t) => t switch
    {
        ActivityType.Email => "E",
        ActivityType.Call => "C",
        ActivityType.LinkedIn => "in",
        ActivityType.Task => "T",
        ActivityType.Event => "M",
        ActivityType.Note => "N",
        _ => "•",
    };

    public static string BadgeClass(this ActivityType t) => t switch
    {
        ActivityType.Email => "ch-badge-email",
        ActivityType.Call => "ch-badge-call",
        ActivityType.LinkedIn => "ch-badge-linkedin",
        ActivityType.Event => "ch-badge-event",
        ActivityType.Cadence => "ch-badge-cadence",
        _ => "ch-badge-task",
    };

    public static string Badge(this StepType t) => t switch
    {
        StepType.Email => "E",
        StepType.Call => "C",
        StepType.LinkedIn => "in",
        StepType.Wait => "W",
        _ => "T",
    };

    public static string BadgeClass(this StepType t) => t switch
    {
        StepType.Email => "ch-badge-email",
        StepType.Call => "ch-badge-call",
        StepType.LinkedIn => "ch-badge-linkedin",
        StepType.Wait => "ch-badge-cadence",
        _ => "ch-badge-task",
    };

    /// <summary>"Today", "Tomorrow", "Overdue 2d" style due text.</summary>
    public static string DueText(DateTime dueLocal, DateTime nowLocal)
    {
        var days = (dueLocal.Date - nowLocal.Date).Days;
        return days switch
        {
            -1 => "Overdue since yesterday",
            < 0 => $"Overdue {-days} days",
            0 => "Today",
            1 => "Tomorrow",
            _ => dueLocal.ToString("d MMM"),
        };
    }

    public static string When(DateTime local, DateTime nowLocal)
    {
        var days = (nowLocal.Date - local.Date).Days;
        return days switch
        {
            0 => "Today " + local.ToString("HH:mm"),
            1 => "Yesterday " + local.ToString("HH:mm"),
            _ when local.Year == nowLocal.Year => local.ToString("d MMM, HH:mm"),
            _ => local.ToString("d MMM yyyy"),
        };
    }
}
