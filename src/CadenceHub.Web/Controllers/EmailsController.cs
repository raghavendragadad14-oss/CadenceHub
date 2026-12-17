using CadenceHub.Core.Entities;
using CadenceHub.Core.Templates;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Infrastructure.Email;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

public class ComposeViewModel
{
    public Guid? LeadId { get; init; }
    public Guid? ContactId { get; init; }
    public string ProspectName { get; init; } = "";
    public string? ToAddress { get; init; }
    public bool OptedOut { get; init; }
    public MailboxConnection? Mailbox { get; init; }
    public Guid? TemplateId { get; init; }
    public List<SelectListItem> Templates { get; init; } = [];
    public string Subject { get; init; } = "";
    public string Body { get; init; } = "";
    public IReadOnlyList<string> UnknownFields { get; init; } = [];
    public string RecordUrl { get; init; } = "/";
}

/// <summary>One-off emails to a lead or contact from the rep's connected mailbox.</summary>
public class EmailsController(AppDbContext db, EmailService email) : AppController
{
    public async Task<IActionResult> Compose(Guid? leadId, Guid? contactId, Guid? templateId)
    {
        ProspectBase? prospect = leadId is { } l ? await db.Leads.FindAsync(l) : contactId is { } c ? await db.Contacts.FindAsync(c) : null;
        if (prospect is null) return NotFound();

        ViewData["ActiveNav"] = leadId is null ? "contacts" : "leads";
        var templates = await db.Templates.AsNoTracking().Where(t => t.Kind == TemplateKind.Email && t.IsActive).OrderBy(t => t.Name).ToListAsync();
        var template = templateId is { } tid ? templates.FirstOrDefault(t => t.Id == tid) : null;

        string subject = "", body = "";
        IReadOnlyList<string> unknown = [];
        if (template is not null)
        {
            var values = await email.MergeValuesAsync(UserId, leadId, contactId);
            subject = MergeFields.Render(template.Subject, values);
            body = MergeFields.Render(template.Body, values);
            unknown = MergeFields.FindUnknown(template.Subject, values).Concat(MergeFields.FindUnknown(template.Body, values)).Distinct().ToList();
        }

        return View(new ComposeViewModel
        {
            LeadId = leadId,
            ContactId = contactId,
            ProspectName = prospect.FullName,
            ToAddress = prospect.Email,
            OptedOut = prospect.EmailOptOut,
            Mailbox = await email.GetMailboxAsync(UserId),
            TemplateId = template?.Id,
            Templates = templates.Select(t => new SelectListItem(t.Name, t.Id.ToString(), t.Id == template?.Id)).ToList(),
            Subject = subject,
            Body = body,
            UnknownFields = unknown,
            RecordUrl = RecordUrl(leadId, contactId),
        });
    }

    [HttpPost]
    public async Task<IActionResult> Send(Guid? leadId, Guid? contactId, string? subject, string? body)
    {
        if (await TryRunAsync(() => email.SendToProspectAsync(new EmailSendRequest(UserId, leadId, contactId, subject ?? "", body ?? ""))))
        {
            Success("Email sent.");
            return LocalRedirect(RecordUrl(leadId, contactId));
        }

        return RedirectToAction(nameof(Compose), new { leadId, contactId });
    }

    private static string RecordUrl(Guid? leadId, Guid? contactId) =>
        leadId is { } l ? $"/Leads/Details/{l}" : $"/Contacts/Details/{contactId}";
}
