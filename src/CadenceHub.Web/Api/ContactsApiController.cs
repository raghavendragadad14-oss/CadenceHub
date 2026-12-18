using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Api;

/// <summary>Contacts: people at accounts you already work with.</summary>
[Route("api/v1/contacts")]
public class ContactsApiController(AppDbContext db, UserManager<AppUser> users) : ApiControllerBase
{
    [HttpGet]
    public async Task<PagedResult<ContactDto>> List(string? q, Guid? accountId, DateTime? updatedSince, string? email, int page = 1, int pageSize = 50)
    {
        var query = db.Contacts.AsNoTracking().Include(c => c.Account).AsQueryable();
        if (Clean(q) is { } text)
        {
            query = query.Where(c => c.LastName.Contains(text) || (c.FirstName != null && c.FirstName.Contains(text))
                                     || (c.Email != null && c.Email.Contains(text)) || (c.Account != null && c.Account.Name.Contains(text)));
        }

        if (Clean(email) is { } e) query = query.Where(c => c.Email == e);
        if (accountId is { } a) query = query.Where(c => c.AccountId == a);
        if (updatedSince is { } since) query = query.Where(c => (c.UpdatedAtUtc ?? c.CreatedAtUtc) >= since.ToUniversalTime());

        var total = await query.CountAsync();
        var items = await query.OrderByDescending(c => c.CreatedAtUtc).ThenBy(c => c.Id)
            .Skip((Page(page) - 1) * Size(pageSize)).Take(Size(pageSize)).ToListAsync();
        return new PagedResult<ContactDto>(items.Select(ContactDto.From).ToList(), Page(page), Size(pageSize), total);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType<ContactDto>(200), ProducesResponseType(404)]
    public async Task<IActionResult> Get(Guid id) =>
        await db.Contacts.AsNoTracking().Include(c => c.Account).FirstOrDefaultAsync(c => c.Id == id) is { } c ? Ok(ContactDto.From(c)) : NotFound();

    [HttpPost, Authorize(Policy = ApiPolicies.Write)]
    [ProducesResponseType<ContactDto>(201), ProducesResponseType(400), ProducesResponseType(409)]
    public async Task<IActionResult> Create(ContactInput input, bool allowDuplicate = false)
    {
        if (Clean(input.LastName) is null) ModelState.AddModelError(nameof(input.LastName), "Last name is required.");
        if (input.OwnerId is { } o && await users.FindByIdAsync(o.ToString()) is not { IsActive: true })
        {
            ModelState.AddModelError(nameof(input.OwnerId), "Owner must be an active user.");
        }

        Account? account = null;
        if (input.AccountId is { } aid && (account = await db.Accounts.FindAsync(aid)) is null)
        {
            ModelState.AddModelError(nameof(input.AccountId), "No account has that id.");
        }

        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        if (!allowDuplicate && Clean(input.Email) is { } email
            && await db.Contacts.Where(c => c.Email == email).Select(c => (Guid?)c.Id).FirstOrDefaultAsync() is { } existing)
        {
            return Conflict(new { title = "A contact with that email already exists.", status = 409, existingId = existing });
        }

        var contact = new Contact { OwnerId = input.OwnerId ?? ActingUserId };
        ApiMapping.Apply(input, contact);
        if (account is null && Clean(input.AccountName) is { } name)
        {
            account = await db.Accounts.FirstOrDefaultAsync(a => a.Name == name)
                      ?? db.Accounts.Add(new Account { Name = name, OwnerId = contact.OwnerId }).Entity;
        }

        contact.Account = account;
        db.Contacts.Add(contact);
        await db.SaveChangesAsync();
        return Created($"/api/v1/contacts/{contact.Id}", ContactDto.From(contact));
    }

    [HttpPatch("{id:guid}"), Authorize(Policy = ApiPolicies.Write)]
    [ProducesResponseType<ContactDto>(200), ProducesResponseType(404)]
    public async Task<IActionResult> Update(Guid id, ContactInput input)
    {
        var contact = await db.Contacts.Include(c => c.Account).FirstOrDefaultAsync(c => c.Id == id);
        if (contact is null) return NotFound();
        if (input.LastName is not null && Clean(input.LastName) is null) ModelState.AddModelError(nameof(input.LastName), "Last name can't be empty.");
        if (input.OwnerId is { } o && await users.FindByIdAsync(o.ToString()) is not { IsActive: true })
        {
            ModelState.AddModelError(nameof(input.OwnerId), "Owner must be an active user.");
        }

        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        ApiMapping.Apply(input, contact);
        if (input.OwnerId is { } owner) contact.OwnerId = owner;
        await db.SaveChangesAsync();
        return Ok(ContactDto.From(contact));
    }
}
