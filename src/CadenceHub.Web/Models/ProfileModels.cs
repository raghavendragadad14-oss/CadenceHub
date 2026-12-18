namespace CadenceHub.Web.Models;

public class ProfileViewModel
{
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string TimeZoneId { get; set; } = "Asia/Kolkata";
    public string Email { get; set; } = "";
    public bool MustChangePassword { get; set; }
    public string? ReturnUrl { get; set; }
}

public class ChangePasswordViewModel
{
    public string? CurrentPassword { get; set; }
    public string? NewPassword { get; set; }
    public string? ConfirmPassword { get; set; }
    public string? ReturnUrl { get; set; }
}
