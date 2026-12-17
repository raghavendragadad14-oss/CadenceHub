using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Core.Security;
using CadenceHub.Infrastructure.Cadences;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Web.Infrastructure;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

/// <summary>Admin screens for lead assignment rules: who gets new leads, in which order rules are checked.</summary>
[Authorize(Roles = Roles.Admin)]
public class AssignmentRulesController(AppDbContext db, UserDirectory users, RecordPanels panels) : AppController
{
    public const int MaxConditions = 5;

    public override void OnActionExecuting(Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext context)
    {
        ViewData["ActiveNav"] = "settings";
        base.OnActionExecuting(context);
    }

    public async Task<IActionResult> Index()
    {
        var names = await users.AllAsync();
        var cadences = await db.Cadences.AsNoTracking().ToDictionaryAsync(c => c.Id, c => (c.Name, c.Status));
        var rules = await db.AssignmentRules.AsNoTracking().Include(r => r.Conditions)
            .OrderBy(r => r.SortOrder).ThenBy(r => r.CreatedAtUtc).ToListAsync();

        var rows = rules.Select((r, i) => new AssignmentRuleRow(
            r.Id, i + 1, r.Name, r.IsActive,
            r.Conditions.Count == 0 ? ["Every new lead"] : r.Conditions.Select(Describe).ToList(),
            r.Mode == AssignMode.SpecificUser
                ? r.AssignToUserId is { } u && names.TryGetValue(u, out var n) ? n.Name : "A user who is no longer active"
                : "Round robin: " + string.Join(", ", r.RoundRobinUsers.Select(id => names.TryGetValue(id, out var x) ? x.Name : "inactive user")),
            r.CadenceId is { } c && cadences.TryGetValue(c, out var cad) ? cad.Name + (cad.Status == CadenceStatus.Active ? "" : " (not active)") : null,
            r.MatchCount, r.LastMatchedAtUtc is { } t ? User.ToLocal(t) : null)).ToList();
        return View(rows);
    }

    public async Task<IActionResult> Create() => await FormView(new AssignmentRuleForm { IsActive = true });

    [HttpPost]
    public async Task<IActionResult> Create(AssignmentRuleForm form)
    {
        var rule = new AssignmentRule
        {
            SortOrder = (await db.AssignmentRules.MaxAsync(r => (int?)r.SortOrder) ?? 0) + 1,
        };
        if (!await TryApplyAsync(form, rule)) return await FormView(form);

        db.AssignmentRules.Add(rule);
        await db.SaveChangesAsync();
        Success($"Rule \"{rule.Name}\" created.");
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Edit(Guid id)
    {
        var rule = await db.AssignmentRules.AsNoTracking().Include(r => r.Conditions).FirstOrDefaultAsync(r => r.Id == id);
        return rule is null ? NotFound() : await FormView(AssignmentRuleForm.From(rule));
    }

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, AssignmentRuleForm form)
    {
        var rule = await db.AssignmentRules.Include(r => r.Conditions).FirstOrDefaultAsync(r => r.Id == id);
        if (rule is null) return NotFound();
        form.Id = id;
        if (!await TryApplyAsync(form, rule)) return await FormView(form);

        await db.SaveChangesAsync();
        Success($"Rule \"{rule.Name}\" saved.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Toggle(Guid id)
    {
        var rule = await db.AssignmentRules.FindAsync(id);
        if (rule is null) return NotFound();
        rule.IsActive = !rule.IsActive;
        await db.SaveChangesAsync();
        Success($"Rule \"{rule.Name}\" {(rule.IsActive ? "turned on" : "turned off")}.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Move(Guid id, int direction)
    {
        var rules = await db.AssignmentRules.OrderBy(r => r.SortOrder).ThenBy(r => r.CreatedAtUtc).ToListAsync();
        var index = rules.FindIndex(r => r.Id == id);
        var other = index + Math.Sign(direction);
        if (index < 0) return NotFound();
        if (other >= 0 && other < rules.Count)
        {
            (rules[index], rules[other]) = (rules[other], rules[index]);
            for (var i = 0; i < rules.Count; i++) rules[i].SortOrder = i + 1;
            await db.SaveChangesAsync();
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Delete(Guid id)
    {
        var rule = await db.AssignmentRules.FindAsync(id);
        if (rule is null) return NotFound();
        db.AssignmentRules.Remove(rule);
        await db.SaveChangesAsync();
        Success($"Rule \"{rule.Name}\" deleted.");
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Checks a sample lead against the active rules, so admins can see which rule would win.</summary>
    [HttpPost]
    public async Task<IActionResult> Test(AssignmentTestForm form)
    {
        var lead = new Lead
        {
            LeadSource = form.LeadSource, Country = form.Country, City = form.City,
            Company = form.Company ?? "", Title = form.Title, Email = form.Email,
        };
        var rules = await db.AssignmentRules.AsNoTracking().Include(r => r.Conditions)
            .Where(r => r.IsActive).OrderBy(r => r.SortOrder).ThenBy(r => r.CreatedAtUtc).ToListAsync();
        var hit = rules.FirstOrDefault(r => AssignmentService.Matches(r, lead));
        TempData["TestResult"] = hit is null
            ? "No rule matches that lead. It would keep the owner picked on the form or import."
            : $"Rule \"{hit.Name}\" would assign that lead.";
        TempData["TestInput"] = System.Text.Json.JsonSerializer.Serialize(form);
        return RedirectToAction(nameof(Index));
    }

    private async Task<bool> TryApplyAsync(AssignmentRuleForm form, AssignmentRule rule)
    {
        var active = (await users.AllAsync()).Keys.ToHashSet();
        if (string.IsNullOrWhiteSpace(form.Name)) ModelState.AddModelError(nameof(form.Name), "Name the rule");

        var conditions = form.Conditions.Where(c => c.Field is not null).ToList();
        foreach (var c in conditions)
        {
            if (c.Operator is RuleOperator.IsAnyOf or RuleOperator.Contains && string.IsNullOrWhiteSpace(c.Value))
            {
                ModelState.AddModelError("", $"Enter a value for the {c.Field!.Value.Label().ToLowerInvariant()} condition.");
            }
        }

        if (form.Mode == AssignMode.SpecificUser && (form.AssignToUserId is not { } u || !active.Contains(u)))
        {
            ModelState.AddModelError(nameof(form.AssignToUserId), "Pick who gets the leads");
        }

        var turn = form.RoundRobinUserIds.Where(active.Contains).Distinct().ToList();
        if (form.Mode == AssignMode.RoundRobin && turn.Count < 2)
        {
            ModelState.AddModelError(nameof(form.RoundRobinUserIds), "Pick at least two people to take turns");
        }

        if (form.CadenceId is { } cid && !await db.Cadences.AnyAsync(c => c.Id == cid && c.Status == CadenceStatus.Active))
        {
            ModelState.AddModelError(nameof(form.CadenceId), "Pick an active cadence, or none");
        }

        if (!ModelState.IsValid) return false;

        rule.Name = form.Name!.Trim();
        rule.IsActive = form.IsActive;
        rule.Mode = form.Mode;
        rule.AssignToUserId = form.Mode == AssignMode.SpecificUser ? form.AssignToUserId : null;
        if (form.Mode == AssignMode.RoundRobin)
        {
            if (!turn.SequenceEqual(rule.RoundRobinUsers)) rule.RoundRobinNext = 0;
            rule.RoundRobinUsers = turn;
        }
        else
        {
            rule.RoundRobinUsers = [];
            rule.RoundRobinNext = 0;
        }

        rule.CadenceId = form.CadenceId;

        db.AssignmentConditions.RemoveRange(rule.Conditions);
        rule.Conditions = conditions.Select(c => new AssignmentCondition
        {
            RuleId = rule.Id,
            Field = c.Field!.Value,
            Operator = c.Operator,
            Value = c.Operator is RuleOperator.IsBlank or RuleOperator.IsNotBlank ? null
                : string.Join(", ", AssignmentService.Values(c.Value)),
        }).ToList();
        return true;
    }

    private async Task<IActionResult> FormView(AssignmentRuleForm form)
    {
        while (form.Conditions.Count < MaxConditions) form.Conditions.Add(new AssignmentConditionForm());
        return View("Form", new AssignmentRuleFormViewModel
        {
            Form = form,
            Users = await users.OptionsAsync(form.AssignToUserId),
            Cadences = await panels.ActiveCadenceOptionsAsync(),
        });
    }

    public static string Describe(AssignmentCondition c) => c.Operator switch
    {
        RuleOperator.IsBlank => $"{c.Field.Label()} is blank",
        RuleOperator.IsNotBlank => $"{c.Field.Label()} is filled in",
        RuleOperator.Contains => $"{c.Field.Label()} contains {c.Value}",
        _ => AssignmentService.Values(c.Value).Count() > 1 ? $"{c.Field.Label()} is one of {c.Value}" : $"{c.Field.Label()} is {c.Value}",
    };
}
