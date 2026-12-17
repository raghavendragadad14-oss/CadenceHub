using CadenceHub.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Infrastructure;

public record UserSummary(Guid Id, string Name, string Initials, string? Email);

/// <summary>Looks up user names for owner columns and owner dropdowns (cached per request).</summary>
public class UserDirectory(UserManager<AppUser> users)
{
    private Dictionary<Guid, UserSummary>? _cache;

    public async Task<Dictionary<Guid, UserSummary>> AllAsync()
    {
        _cache ??= (await users.Users
                .Where(u => u.IsActive)
                .OrderBy(u => u.FirstName).ThenBy(u => u.LastName)
                .ToListAsync())
            .ToDictionary(u => u.Id, u => new UserSummary(u.Id, u.FullName.Length > 0 ? u.FullName : u.Email ?? "", u.Initials, u.Email));
        return _cache;
    }

    public async Task<string> NameAsync(Guid id) =>
        (await AllAsync()).TryGetValue(id, out var u) ? u.Name : "Unknown user";

    public async Task<List<SelectListItem>> OptionsAsync(Guid? selected) =>
        (await AllAsync()).Values
            .Select(u => new SelectListItem(u.Name, u.Id.ToString(), u.Id == selected))
            .ToList();
}
