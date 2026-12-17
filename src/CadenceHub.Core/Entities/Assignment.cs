using CadenceHub.Core.Common;

namespace CadenceHub.Core.Entities;

public enum RuleField
{
    LeadSource = 0,
    Country = 1,
    City = 2,
    Company = 3,
    Title = 4,
    EmailDomain = 5,
}

public enum RuleOperator
{
    /// <summary>Equals one of a comma-separated list, ignoring case.</summary>
    IsAnyOf = 0,
    Contains = 1,
    IsBlank = 2,
    IsNotBlank = 3,
}

public enum AssignMode
{
    SpecificUser = 0,

    /// <summary>Takes turns between the chosen users, skipping inactive ones.</summary>
    RoundRobin = 1,
}

/// <summary>
/// Gives new leads an owner (and optionally a cadence). Active rules are checked in order;
/// the first one whose conditions all match wins.
/// </summary>
public class AssignmentRule : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;

    public List<AssignmentCondition> Conditions { get; set; } = [];

    public AssignMode Mode { get; set; }
    public Guid? AssignToUserId { get; set; }

    /// <summary>Round robin: comma-separated user ids, in turn order.</summary>
    public string? RoundRobinUserIds { get; set; }

    /// <summary>Round robin: index of the user who gets the next lead.</summary>
    public int RoundRobinNext { get; set; }

    /// <summary>Also add matching leads to this cadence, worked by their new owner.</summary>
    public Guid? CadenceId { get; set; }

    public int MatchCount { get; set; }
    public DateTime? LastMatchedAtUtc { get; set; }

    public List<Guid> RoundRobinUsers
    {
        get => (RoundRobinUserIds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToList();
        set => RoundRobinUserIds = value.Count == 0 ? null : string.Join(",", value);
    }
}

public class AssignmentCondition : BaseEntity
{
    public Guid RuleId { get; set; }
    public RuleField Field { get; set; }
    public RuleOperator Operator { get; set; }
    public string? Value { get; set; }
}
