using System.ComponentModel.DataAnnotations;
using CadenceHub.Core.Entities;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace CadenceHub.Web.Models;

public class ProspectRow
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public string? Company { get; init; }
    public Guid? AccountId { get; init; }
    public string? Title { get; init; }
    public string? Email { get; init; }
    public string? Phone { get; init; }
    public LeadStatus? Status { get; init; }
    public string? LeadSource { get; init; }
    public string OwnerName { get; init; } = "";
    public string? CadenceName { get; init; }
    public EnrollmentStatus? CadenceStatus { get; init; }
}

public class ProspectListViewModel
{
    public bool IsLead { get; init; }
    public Paged<ProspectRow> Rows { get; init; } = new([], 1, 50, 0);
    public string? Q { get; init; }
    public string Scope { get; init; } = "mine";
    public LeadStatus? Status { get; init; }
    public List<SelectListItem> ActiveCadences { get; init; } = [];
    public List<SelectListItem> Reps { get; init; } = [];
}

/// <summary>Create/edit form for a lead or a contact.</summary>
public class ProspectForm
{
    public Guid? Id { get; set; }

    [Display(Name = "First name"), StringLength(100)]
    public string? FirstName { get; set; }

    [Display(Name = "Last name"), Required(ErrorMessage = "Enter a last name"), StringLength(100)]
    public string LastName { get; set; } = "";

    [StringLength(150)]
    public string? Title { get; set; }

    [EmailAddress(ErrorMessage = "Enter a valid email address"), StringLength(256)]
    public string? Email { get; set; }

    [StringLength(40)]
    public string? Phone { get; set; }

    [Display(Name = "Mobile"), StringLength(40)]
    public string? MobilePhone { get; set; }

    [Display(Name = "LinkedIn URL"), Url(ErrorMessage = "Enter a full URL, starting with https://"), StringLength(300)]
    public string? LinkedInUrl { get; set; }

    [StringLength(100)]
    public string? City { get; set; }

    [StringLength(100)]
    public string? Country { get; set; }

    [Display(Name = "Lead source"), StringLength(100)]
    public string? LeadSource { get; set; }

    [Display(Name = "Do not call")]
    public bool DoNotCall { get; set; }

    [Display(Name = "Email opt out")]
    public bool EmailOptOut { get; set; }

    [Display(Name = "Owner")]
    public Guid OwnerId { get; set; }

    /// <summary>New leads only: let the assignment rules pick the owner.</summary>
    public bool UseAssignmentRules { get; set; }

    // Lead only
    [StringLength(200)]
    public string? Company { get; set; }

    public LeadStatus Status { get; set; } = LeadStatus.New;

    // Contact only
    [Display(Name = "Account")]
    public Guid? AccountId { get; set; }

    public void CopyTo(ProspectBase p)
    {
        p.FirstName = Clean(FirstName);
        p.LastName = LastName.Trim();
        p.Title = Clean(Title);
        p.Email = Clean(Email);
        p.Phone = Clean(Phone);
        p.MobilePhone = Clean(MobilePhone);
        p.LinkedInUrl = Clean(LinkedInUrl);
        p.City = Clean(City);
        p.Country = Clean(Country);
        p.LeadSource = Clean(LeadSource);
        p.DoNotCall = DoNotCall;
        p.EmailOptOut = EmailOptOut;
        p.OwnerId = OwnerId;
        if (p is Lead lead)
        {
            lead.Company = Company?.Trim() ?? "";
            lead.Status = Status;
        }
        else if (p is Contact contact)
        {
            contact.AccountId = AccountId;
        }
    }

    public static ProspectForm From(ProspectBase p) => new()
    {
        Id = p.Id,
        FirstName = p.FirstName,
        LastName = p.LastName,
        Title = p.Title,
        Email = p.Email,
        Phone = p.Phone,
        MobilePhone = p.MobilePhone,
        LinkedInUrl = p.LinkedInUrl,
        City = p.City,
        Country = p.Country,
        LeadSource = p.LeadSource,
        DoNotCall = p.DoNotCall,
        EmailOptOut = p.EmailOptOut,
        OwnerId = p.OwnerId,
        Company = (p as Lead)?.Company,
        Status = (p as Lead)?.Status ?? LeadStatus.New,
        AccountId = (p as Contact)?.AccountId,
    };

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

public class ProspectFormViewModel
{
    public bool IsLead { get; init; }
    public ProspectForm Form { get; init; } = new();
    public List<SelectListItem> Owners { get; init; } = [];
    public List<SelectListItem> Accounts { get; init; } = [];
}

public class ProspectRecordViewModel
{
    public ProspectBase Prospect { get; init; } = null!;
    public bool IsLead => Prospect is Lead;
    public string? Company { get; init; }
    public Guid? AccountId { get; init; }
    public string OwnerName { get; init; } = "";
    public string? LocalTimeText { get; init; }
    public CadencePanelViewModel Cadence { get; init; } = new();
    public ActivityPanelViewModel Activity { get; init; } = new();
    public List<CadenceHistoryRow> History { get; init; } = [];
}

public class AccountForm
{
    public Guid? Id { get; set; }

    [Required(ErrorMessage = "Enter the account name"), StringLength(200)]
    public string Name { get; set; } = "";

    [Url(ErrorMessage = "Enter a full URL, starting with https://"), StringLength(300)]
    public string? Website { get; set; }

    [StringLength(100)]
    public string? Industry { get; set; }

    [StringLength(40)]
    public string? Phone { get; set; }

    [StringLength(100)]
    public string? City { get; set; }

    [StringLength(100)]
    public string? Country { get; set; }

    [Range(0, 10_000_000, ErrorMessage = "Enter a number of employees")]
    public int? Employees { get; set; }

    [Display(Name = "Owner")]
    public Guid OwnerId { get; set; }
}

public class AccountFormViewModel
{
    public AccountForm Form { get; init; } = new();
    public List<SelectListItem> Owners { get; init; } = [];
}

public record AccountRow(Guid Id, string Name, string? Industry, string? City, int Contacts, string OwnerName);

public class AccountListViewModel
{
    public Paged<AccountRow> Rows { get; init; } = new([], 1, 50, 0);
    public string? Q { get; init; }
}

public class AccountRecordViewModel
{
    public Account Account { get; init; } = null!;
    public string OwnerName { get; init; } = "";
    public List<ProspectRow> Contacts { get; init; } = [];
    public ActivityPanelViewModel Activity { get; init; } = new();
}

public record SearchResult(string Kind, Guid Id, string Title, string? Subtitle, string Url);

public class SearchViewModel
{
    public string? Q { get; init; }
    public List<SearchResult> Results { get; init; } = [];
}
