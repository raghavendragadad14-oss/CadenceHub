using System.ComponentModel.DataAnnotations;
using CadenceHub.Core.Entities;

namespace CadenceHub.Web.Api;

/// <summary>A page of results. Use page and pageSize (up to 200) to walk through everything.</summary>
public record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

public record LeadDto(
    Guid Id, string? FirstName, string LastName, string Company, string? Title, string? Email, string? Phone,
    string? MobilePhone, string? LinkedInUrl, string? City, string? Country, string? LeadSource, string Status,
    bool DoNotCall, bool EmailOptOut, Guid OwnerId, DateTime CreatedAt, DateTime? UpdatedAt)
{
    public static LeadDto From(Lead l) => new(
        l.Id, l.FirstName, l.LastName, l.Company, l.Title, l.Email, l.Phone, l.MobilePhone, l.LinkedInUrl, l.City, l.Country,
        l.LeadSource, l.Status.ToString(), l.DoNotCall, l.EmailOptOut, l.OwnerId, l.CreatedAtUtc, l.UpdatedAtUtc);
}

public record ContactDto(
    Guid Id, string? FirstName, string LastName, Guid? AccountId, string? AccountName, string? Title, string? Email, string? Phone,
    string? MobilePhone, string? LinkedInUrl, string? City, string? Country, string? LeadSource,
    bool DoNotCall, bool EmailOptOut, Guid OwnerId, DateTime CreatedAt, DateTime? UpdatedAt)
{
    public static ContactDto From(Contact c) => new(
        c.Id, c.FirstName, c.LastName, c.AccountId, c.Account?.Name, c.Title, c.Email, c.Phone, c.MobilePhone, c.LinkedInUrl,
        c.City, c.Country, c.LeadSource, c.DoNotCall, c.EmailOptOut, c.OwnerId, c.CreatedAtUtc, c.UpdatedAtUtc);
}

/// <summary>Fields for creating a prospect, or changing one with PATCH (only the fields you send change; send "" to clear one).</summary>
public class ProspectInput
{
    [StringLength(100)] public string? FirstName { get; set; }
    [StringLength(100)] public string? LastName { get; set; }
    [StringLength(150)] public string? Title { get; set; }
    [StringLength(256), EmailAddress] public string? Email { get; set; }
    [StringLength(40)] public string? Phone { get; set; }
    [StringLength(40)] public string? MobilePhone { get; set; }
    [StringLength(300), Url] public string? LinkedInUrl { get; set; }
    [StringLength(100)] public string? City { get; set; }
    [StringLength(100)] public string? Country { get; set; }
    [StringLength(100)] public string? LeadSource { get; set; }
    public bool? DoNotCall { get; set; }
    public bool? EmailOptOut { get; set; }

    /// <summary>Owner. Defaults to the API key's user.</summary>
    public Guid? OwnerId { get; set; }
}

public class LeadInput : ProspectInput
{
    [StringLength(200)] public string? Company { get; set; }

    /// <summary>New, Working, Nurturing, Qualified, Unqualified or Converted.</summary>
    public LeadStatus? Status { get; set; }

    /// <summary>Create only: let the assignment rules pick the owner (and maybe a cadence).</summary>
    public bool AssignByRules { get; set; }

    /// <summary>Create only: also add the lead to this active cadence.</summary>
    public Guid? CadenceId { get; set; }
}

public class ContactInput : ProspectInput
{
    /// <summary>Links the contact to an account with this name, creating the account if needed.</summary>
    [StringLength(200)] public string? AccountName { get; set; }
    public Guid? AccountId { get; set; }
}

public record LeadCreated(LeadDto Lead, string? AssignedByRule, bool AddedToCadence);

public record CadenceDto(Guid Id, string Name, string Status, int Steps, int InCadence);

public class EnrollInput
{
    public List<Guid> LeadIds { get; set; } = [];
    public List<Guid> ContactIds { get; set; } = [];

    /// <summary>Who works the steps. Defaults to each prospect's owner.</summary>
    public Guid? AssignedToUserId { get; set; }
}

public record EnrollResultDto(int Enrolled, int AlreadyInCadence, int NotFound);

public record ActivityDto(
    Guid Id, string Type, string Subject, string? Body, string? Outcome, DateTime OccurredAt, DateTime? DueAt, bool Completed,
    Guid? LeadId, Guid? ContactId, Guid OwnerId);

public enum ApiActivityType { Note, Call, Task, Meeting }

public class ActivityInput
{
    [Required] public ApiActivityType? Type { get; set; }
    public Guid? LeadId { get; set; }
    public Guid? ContactId { get; set; }
    [StringLength(300)] public string? Subject { get; set; }
    [StringLength(8000)] public string? Body { get; set; }

    /// <summary>Calls only: Connected, LeftVoicemail, NoAnswer or WrongNumber.</summary>
    public StepOutcome? Outcome { get; set; }

    /// <summary>When it happened (notes, calls) or is due (tasks, meetings). Defaults to now.</summary>
    public DateTime? At { get; set; }
}

public record UserDto(Guid Id, string Name, string Email, string TimeZone);
