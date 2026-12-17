using CadenceHub.Core.Entities;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace CadenceHub.Web.Models;

public record AssignmentRuleRow(
    Guid Id, int Position, string Name, bool IsActive, List<string> Conditions,
    string AssignTo, string? CadenceName, int MatchCount, DateTime? LastMatched);

public class AssignmentConditionForm
{
    public RuleField? Field { get; set; }
    public RuleOperator Operator { get; set; }
    public string? Value { get; set; }
}

public class AssignmentRuleForm
{
    public Guid? Id { get; set; }
    public string? Name { get; set; }
    public bool IsActive { get; set; }
    public List<AssignmentConditionForm> Conditions { get; set; } = [];
    public AssignMode Mode { get; set; }
    public Guid? AssignToUserId { get; set; }
    public List<Guid> RoundRobinUserIds { get; set; } = [];
    public Guid? CadenceId { get; set; }

    public static AssignmentRuleForm From(AssignmentRule r) => new()
    {
        Id = r.Id,
        Name = r.Name,
        IsActive = r.IsActive,
        Conditions = r.Conditions.OrderBy(c => c.CreatedAtUtc)
            .Select(c => new AssignmentConditionForm { Field = c.Field, Operator = c.Operator, Value = c.Value }).ToList(),
        Mode = r.Mode,
        AssignToUserId = r.AssignToUserId,
        RoundRobinUserIds = r.RoundRobinUsers,
        CadenceId = r.CadenceId,
    };
}

public class AssignmentRuleFormViewModel
{
    public AssignmentRuleForm Form { get; init; } = new();
    public List<SelectListItem> Users { get; init; } = [];
    public List<SelectListItem> Cadences { get; init; } = [];
}

public class AssignmentTestForm
{
    public string? LeadSource { get; set; }
    public string? Country { get; set; }
    public string? City { get; set; }
    public string? Company { get; set; }
    public string? Title { get; set; }
    public string? Email { get; set; }
}
