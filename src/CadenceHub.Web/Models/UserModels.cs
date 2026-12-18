using CadenceHub.Infrastructure.Identity;

namespace CadenceHub.Web.Models;

public record UserRow(
    Guid Id, string Name, string Email, List<string> Roles, bool IsActive, bool MustChangePassword,
    DateTime? LastSignIn, int OpenSteps, bool IsMe);

public class UserForm
{
    public Guid? Id { get; set; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? Email { get; set; }
    public string TimeZoneId { get; set; } = "Asia/Kolkata";
    public List<string> Roles { get; set; } = [];
    public bool IsActive { get; set; } = true;
}

public class DeactivateViewModel
{
    public AppUser User { get; init; } = null!;
    public List<(Guid Id, string Name)> Others { get; init; } = [];
    public int OpenSteps { get; init; }
    public int LiveEnrollments { get; init; }
    public int Leads { get; init; }
    public int Contacts { get; init; }
    public int Accounts { get; init; }
}
