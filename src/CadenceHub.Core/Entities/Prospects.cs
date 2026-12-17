using CadenceHub.Core.Common;

namespace CadenceHub.Core.Entities;

/// <summary>A company. Contacts belong to an account.</summary>
public class Account : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public string? Website { get; set; }
    public string? Industry { get; set; }
    public string? Phone { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public int? Employees { get; set; }
    public Guid OwnerId { get; set; }

    public List<Contact> Contacts { get; set; } = [];
}

/// <summary>Fields shared by leads and contacts, the two kinds of prospect a cadence can work.</summary>
public abstract class ProspectBase : BaseEntity
{
    public string? FirstName { get; set; }
    public string LastName { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? MobilePhone { get; set; }
    public string? LinkedInUrl { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public string? TimeZoneId { get; set; }
    public string? LeadSource { get; set; }
    public bool DoNotCall { get; set; }
    public bool EmailOptOut { get; set; }
    public Guid OwnerId { get; set; }

    public string FullName => string.IsNullOrWhiteSpace(FirstName) ? LastName : $"{FirstName} {LastName}";
}

/// <summary>A prospect not yet qualified; company is free text.</summary>
public class Lead : ProspectBase
{
    public string Company { get; set; } = string.Empty;
    public LeadStatus Status { get; set; } = LeadStatus.New;
}

/// <summary>A person at an account.</summary>
public class Contact : ProspectBase
{
    public Guid? AccountId { get; set; }
    public Account? Account { get; set; }
}
