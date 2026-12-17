using CadenceHub.Core.Common;

namespace CadenceHub.Core.Entities;

/// <summary>
/// Reusable content used by cadence steps: an email template (subject + body),
/// a call script, or a LinkedIn note. Bodies may contain merge fields like {FirstName}.
/// </summary>
public class Template : BaseEntity
{
    public TemplateKind Kind { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Subject { get; set; }
    public string Body { get; set; } = string.Empty;
    public string? Folder { get; set; }
    public bool IsActive { get; set; } = true;
    public Guid OwnerId { get; set; }
}
