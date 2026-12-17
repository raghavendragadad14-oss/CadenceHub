using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Infrastructure.Cadences;

/// <summary>Which rule matched a lead, who now owns it, and the cadence to add it to (if any).</summary>
public record RuleMatch(Guid RuleId, string RuleName, Guid OwnerId, Guid? CadenceId);

/// <summary>
/// Picks owners for new leads. Active rules are checked in order and the first rule whose
/// conditions all match wins. A rule with no conditions matches every lead, so it works as a catch-all.
/// </summary>
public class AssignmentService(AppDbContext db, IClock clock)
{
    private List<AssignmentRule>? rules;
    private HashSet<Guid>? activeUsers;

    public async Task<bool> HasActiveRulesAsync(CancellationToken ct = default) =>
        await db.AssignmentRules.AnyAsync(r => r.IsActive, ct);

    /// <summary>
    /// Sets the lead's owner from the first matching rule and counts the match.
    /// The caller saves; the returned cadence is for the caller to enroll the lead in after saving.
    /// Returns null (owner unchanged) when no rule matches.
    /// </summary>
    public async Task<RuleMatch?> AssignAsync(Lead lead, CancellationToken ct = default)
    {
        rules ??= await db.AssignmentRules.Include(r => r.Conditions)
            .Where(r => r.IsActive).OrderBy(r => r.SortOrder).ThenBy(r => r.CreatedAtUtc).ToListAsync(ct);
        activeUsers ??= (await db.Users.Where(u => u.IsActive).Select(u => u.Id).ToListAsync(ct)).ToHashSet();

        foreach (var rule in rules)
        {
            if (!Matches(rule, lead)) continue;

            var owner = PickOwner(rule);
            if (owner is null) continue; // nobody active to give it to: try the next rule

            lead.OwnerId = owner.Value;
            rule.MatchCount++;
            rule.LastMatchedAtUtc = clock.UtcNow;
            return new RuleMatch(rule.Id, rule.Name, owner.Value, rule.CadenceId);
        }

        return null;
    }

    private Guid? PickOwner(AssignmentRule rule)
    {
        if (rule.Mode == AssignMode.SpecificUser)
        {
            return rule.AssignToUserId is { } id && activeUsers!.Contains(id) ? id : null;
        }

        var turn = rule.RoundRobinUsers;
        for (var i = 0; i < turn.Count; i++)
        {
            var index = (rule.RoundRobinNext + i) % turn.Count;
            if (!activeUsers!.Contains(turn[index])) continue;
            rule.RoundRobinNext = (index + 1) % turn.Count;
            return turn[index];
        }

        return null;
    }

    public static bool Matches(AssignmentRule rule, Lead lead) =>
        rule.Conditions.All(c => Matches(c, FieldValue(c.Field, lead)));

    public static bool Matches(AssignmentCondition c, string? value)
    {
        value = value?.Trim();
        var blank = string.IsNullOrEmpty(value);
        return c.Operator switch
        {
            RuleOperator.IsBlank => blank,
            RuleOperator.IsNotBlank => !blank,
            RuleOperator.Contains => !blank && Values(c.Value).Any(v => value!.Contains(v, StringComparison.OrdinalIgnoreCase)),
            _ => !blank && Values(c.Value).Any(v => string.Equals(v, value, StringComparison.OrdinalIgnoreCase)),
        };
    }

    public static IEnumerable<string> Values(string? list) =>
        (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static string? FieldValue(RuleField field, Lead lead) => field switch
    {
        RuleField.LeadSource => lead.LeadSource,
        RuleField.Country => lead.Country,
        RuleField.City => lead.City,
        RuleField.Company => lead.Company,
        RuleField.Title => lead.Title,
        RuleField.EmailDomain => lead.Email is { } e && e.IndexOf('@') is var at and >= 0 ? e[(at + 1)..] : null,
        _ => null,
    };
}
