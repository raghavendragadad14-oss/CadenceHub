using CadenceHub.Core.Abstractions;
using CadenceHub.Core.Common;
using CadenceHub.Core.Entities;
using CadenceHub.Core.Security;
using CadenceHub.Infrastructure.Cadences;
using CadenceHub.Infrastructure.Data;
using CadenceHub.Web.Infrastructure;
using CadenceHub.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace CadenceHub.Web.Controllers;

/// <summary>Cadence list, builder, status changes, members, and adding or removing prospects.</summary>
public class CadencesController(AppDbContext db, CadenceEngine engine, UserDirectory users, IClock clock) : AppController
{
    private bool CanManage => User.IsInRole(Roles.Admin) || User.IsInRole(Roles.CadenceCreator);

    public async Task<IActionResult> Index(string show = "current")
    {
        ViewData["ActiveNav"] = "cadences";
        var query = db.Cadences.AsNoTracking();
        query = show == "archived" ? query.Where(c => c.Status == CadenceStatus.Archived) : query.Where(c => c.Status != CadenceStatus.Archived);
        var names = await users.AllAsync();
        var rows = (await query.OrderBy(c => c.Name)
                .Select(c => new
                {
                    c.Id, c.Name, c.Status, c.OwnerId, c.CreatedAtUtc, c.UpdatedAtUtc,
                    Steps = c.Steps.Count,
                    Active = c.Enrollments.Count(e => e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused),
                    Completed = c.Enrollments.Count(e => e.Status == EnrollmentStatus.Completed),
                })
                .ToListAsync())
            .Select(c => new CadenceRow(c.Id, c.Name, c.Status, c.Steps, c.Active, c.Completed,
                names.GetValueOrDefault(c.OwnerId)?.Name ?? "", User.ToLocal(c.UpdatedAtUtc ?? c.CreatedAtUtc)))
            .ToList();
        ViewData["Show"] = show;
        ViewData["CanManage"] = CanManage;
        return View(rows);
    }

    public async Task<IActionResult> Details(Guid id, string tab = "steps", string members = "live", Guid? editStep = null)
    {
        var cadence = await db.Cadences.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
        if (cadence is null) return NotFound();

        ViewData["ActiveNav"] = "cadences";
        var steps = await db.CadenceSteps.AsNoTracking().Where(s => s.CadenceId == id).OrderBy(s => s.Order)
            .Select(s => new StepView(s.Id, s.Order, s.Type, s.Name, s.DelayDays, s.Priority, s.TemplateId,
                s.Template != null ? s.Template.Name : null, s.LinkedInAction, s.Instructions,
                db.StepTasks.Count(t => t.CadenceStepId == s.Id && t.Status == StepTaskStatus.Open), s.AutoSend))
            .ToListAsync();
        var stepIds = steps.Select(s => s.Id).ToList();
        var branches = await db.StepBranches.AsNoTracking().Where(b => stepIds.Contains(b.CadenceStepId)).ToListAsync();
        var byId = steps.ToDictionary(s => s.Id);
        steps = steps.Select(s => s with
        {
            Branches = branches.Where(b => b.CadenceStepId == s.Id)
                .OrderBy(b => b.Outcome)
                .Select(b => new BranchView(b.Outcome, b.Action,
                    b.TargetStepId is { } t && byId.TryGetValue(t, out var ts) ? ts.Order : null,
                    b.TargetStepId is { } t2 && byId.TryGetValue(t2, out var ts2) ? ts2.Name : null))
                .ToList(),
            BranchTargets = branches.Where(b => b.CadenceStepId == s.Id)
                .ToDictionary(b => b.Outcome, b => b.Action == BranchAction.EndCadence ? (Guid?)null : b.TargetStepId),
        }).ToList();

        var live = await db.CadenceEnrollments.CountAsync(e => e.CadenceId == id && (e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused));
        var completed = await db.CadenceEnrollments.CountAsync(e => e.CadenceId == id && e.Status == EnrollmentStatus.Completed);

        var memberRows = new List<MemberRow>();
        if (tab == "members")
        {
            var names = await users.AllAsync();
            var q = db.CadenceEnrollments.AsNoTracking().Where(e => e.CadenceId == id);
            q = members switch
            {
                "completed" => q.Where(e => e.Status == EnrollmentStatus.Completed),
                "removed" => q.Where(e => e.Status == EnrollmentStatus.Removed),
                _ => q.Where(e => e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused),
            };
            var nowLocal = User.ToLocal(clock.UtcNow);
            memberRows = (await q.OrderByDescending(e => e.EnrolledAtUtc).Take(500)
                    .Select(e => new
                    {
                        e.Id, e.LeadId, e.ContactId, e.Status, e.CurrentStepOrder, e.AssignedToId, e.EnrolledAtUtc,
                        LeadFirst = e.Lead != null ? e.Lead.FirstName : null, LeadLast = e.Lead != null ? e.Lead.LastName : null, LeadCompany = e.Lead != null ? e.Lead.Company : null,
                        ContactFirst = e.Contact != null ? e.Contact.FirstName : null, ContactLast = e.Contact != null ? e.Contact.LastName : null,
                        ContactCompany = e.Contact != null && e.Contact.Account != null ? e.Contact.Account.Name : null,
                        NextDue = e.Tasks.Where(t => t.Status == StepTaskStatus.Open).OrderBy(t => t.DueAtUtc).Select(t => (DateTime?)t.DueAtUtc).FirstOrDefault(),
                    })
                    .ToListAsync())
                .Select(e => new MemberRow(
                    e.Id, (e.LeadId ?? e.ContactId)!.Value, e.LeadId != null,
                    e.LeadId != null ? $"{e.LeadFirst} {e.LeadLast}".Trim() : $"{e.ContactFirst} {e.ContactLast}".Trim(),
                    e.LeadCompany ?? e.ContactCompany, e.Status, e.CurrentStepOrder,
                    names.GetValueOrDefault(e.AssignedToId)?.Name ?? "", User.ToLocal(e.EnrolledAtUtc),
                    e.NextDue is { } d ? Ui.DueText(User.ToLocal(d), nowLocal) : null))
                .ToList();
        }

        var templates = (await db.Templates.AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.Name)
                .Select(t => new { t.Id, t.Name, t.Kind }).ToListAsync())
            .GroupBy(t => t.Kind)
            .ToDictionary(g => g.Key, g => g.Select(t => new SelectListItem(t.Name, t.Id.ToString())).ToList());

        return View(new CadenceDetailsViewModel
        {
            Cadence = cadence,
            OwnerName = await users.NameAsync(cadence.OwnerId),
            Steps = steps,
            Tab = tab == "members" ? "members" : "steps",
            CanEdit = CanManage && cadence.Status != CadenceStatus.Archived,
            LiveMembers = live,
            CompletedMembers = completed,
            Members = memberRows,
            MemberFilter = members,
            Templates = templates,
            EditStepId = editStep,
        });
    }

    [Authorize(Roles = Roles.CadenceManagers)]
    public IActionResult Create()
    {
        ViewData["ActiveNav"] = "cadences";
        return View(new CadenceForm());
    }

    [HttpPost, Authorize(Roles = Roles.CadenceManagers)]
    public async Task<IActionResult> Create(CadenceForm form)
    {
        if (!ModelState.IsValid)
        {
            ViewData["ActiveNav"] = "cadences";
            return View(form);
        }

        var cadence = new Cadence { Name = form.Name.Trim(), Description = Clean(form.Description), OwnerId = UserId };
        db.Cadences.Add(cadence);
        await db.SaveChangesAsync();
        Success("Cadence created. Add its steps, then activate it.");
        return RedirectToAction(nameof(Details), new { id = cadence.Id });
    }

    [HttpPost, Authorize(Roles = Roles.CadenceManagers)]
    public async Task<IActionResult> Rename(Guid id, CadenceForm form)
    {
        var cadence = await db.Cadences.FindAsync(id);
        if (cadence is null) return NotFound();
        if (!ModelState.IsValid)
        {
            Error("Enter a name of up to 200 characters.");
        }
        else
        {
            cadence.Name = form.Name.Trim();
            cadence.Description = Clean(form.Description);
            await db.SaveChangesAsync();
            Success("Cadence saved.");
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    // ---- Steps ----

    [HttpPost, Authorize(Roles = Roles.CadenceManagers)]
    public async Task<IActionResult> AddStep(Guid id, StepForm form)
    {
        var cadence = await db.Cadences.Include(c => c.Steps).FirstOrDefaultAsync(c => c.Id == id);
        if (cadence is null) return NotFound();

        await TryRunAsync(async () =>
        {
            EnsureEditable(cadence);
            var step = new CadenceStep { CadenceId = id, Order = cadence.Steps.Count + 1 };
            await ApplyStepAsync(form, step);
            db.CadenceSteps.Add(step);
            await db.SaveChangesAsync();
            Success($"Step {step.Order} added.");
        });
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Roles = Roles.CadenceManagers)]
    public async Task<IActionResult> UpdateStep([FromRoute] Guid id, StepForm form)
    {
        var step = await db.CadenceSteps.Include(s => s.Cadence).FirstOrDefaultAsync(s => s.Id == form.Id && s.CadenceId == id);
        if (step is null) return NotFound();

        await TryRunAsync(async () =>
        {
            EnsureEditable(step.Cadence!);
            if (form.Type != step.Type && await HasLiveMembers(id))
            {
                throw new BusinessRuleException("You can't change a step's type while prospects are in the cadence. Edit its content instead.");
            }

            await ApplyStepAsync(form, step);
            await ApplyBranchesAsync(step, form.Branches);
            await db.SaveChangesAsync();
            Success($"Step {step.Order} saved.");
        });
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Roles = Roles.CadenceManagers)]
    public async Task<IActionResult> DeleteStep(Guid id, Guid stepId)
    {
        var cadence = await db.Cadences.Include(c => c.Steps).FirstOrDefaultAsync(c => c.Id == id);
        var step = cadence?.Steps.FirstOrDefault(s => s.Id == stepId);
        if (cadence is null || step is null) return NotFound();

        await TryRunAsync(async () =>
        {
            EnsureEditable(cadence);
            await EnsureNoLiveMembers(id, "remove steps");
            if (await db.StepTasks.AnyAsync(t => t.CadenceStepId == stepId))
            {
                throw new BusinessRuleException("This step has history from earlier prospects, so it can't be deleted. Create a new cadence instead, or keep the step.");
            }

            db.StepBranches.RemoveRange(await db.StepBranches.Where(b => b.TargetStepId == stepId).ToListAsync());
            db.CadenceSteps.Remove(step);
            foreach (var s in cadence.Steps.Where(s => s.Order > step.Order))
            {
                s.Order--;
            }

            await db.SaveChangesAsync();
            Success("Step deleted.");
        });
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Roles = Roles.CadenceManagers)]
    public async Task<IActionResult> MoveStep(Guid id, Guid stepId, int direction)
    {
        var cadence = await db.Cadences.Include(c => c.Steps).FirstOrDefaultAsync(c => c.Id == id);
        var step = cadence?.Steps.FirstOrDefault(s => s.Id == stepId);
        if (cadence is null || step is null) return NotFound();

        await TryRunAsync(async () =>
        {
            EnsureEditable(cadence);
            await EnsureNoLiveMembers(id, "reorder steps");
            var other = cadence.Steps.FirstOrDefault(s => s.Order == step.Order + Math.Sign(direction));
            if (other is null) return;

            // Swap through a temporary value so the unique (CadenceId, Order) index is never violated.
            var (a, b) = (step.Order, other.Order);
            step.Order = 0;
            await db.SaveChangesAsync();
            other.Order = a;
            await db.SaveChangesAsync();
            step.Order = b;
            await db.SaveChangesAsync();
            if (await PruneBackwardBranchesAsync(cadence) is > 0 and var removed)
            {
                Error($"{removed} branch{(removed == 1 ? "" : "es")} would now go backwards, so {(removed == 1 ? "it was" : "they were")} removed. Check the branches on the moved steps.");
            }
        });
        return RedirectToAction(nameof(Details), new { id });
    }

    // ---- Status ----

    [HttpPost, Authorize(Roles = Roles.CadenceManagers)]
    public async Task<IActionResult> Activate(Guid id)
    {
        var cadence = await db.Cadences.Include(c => c.Steps).FirstOrDefaultAsync(c => c.Id == id);
        if (cadence is null) return NotFound();

        if (cadence.Steps.Count == 0)
        {
            Error("Add at least one step before activating.");
        }
        else if (cadence.Steps.All(s => s.Type == StepType.Wait))
        {
            Error("Add at least one email, call, LinkedIn or task step before activating.");
        }
        else
        {
            var wasPaused = cadence.Status == CadenceStatus.Paused;
            cadence.Status = CadenceStatus.Active;
            await db.SaveChangesAsync();
            Success(wasPaused ? "Cadence resumed. Its steps show in work queues again." : "Cadence is active. You can now add prospects.");
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Roles = Roles.CadenceManagers)]
    public async Task<IActionResult> Pause(Guid id)
    {
        var cadence = await db.Cadences.FindAsync(id);
        if (cadence is null) return NotFound();
        if (cadence.Status == CadenceStatus.Active)
        {
            cadence.Status = CadenceStatus.Paused;
            await db.SaveChangesAsync();
            Success("Cadence paused. Its steps are hidden from work queues and no one can be added until you resume it.");
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Roles = Roles.CadenceManagers)]
    public async Task<IActionResult> Archive(Guid id)
    {
        var cadence = await db.Cadences.FindAsync(id);
        if (cadence is null) return NotFound();

        if (await HasLiveMembers(id))
        {
            Error("Remove the prospects still in this cadence before archiving it.");
        }
        else
        {
            cadence.Status = CadenceStatus.Archived;
            await db.SaveChangesAsync();
            Success("Cadence archived.");
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    // ---- Members ----

    [HttpPost]
    public async Task<IActionResult> Enroll(EnrollInput input)
    {
        var prospects = input.LeadIds.Select(ProspectRef.ForLead).Concat(input.ContactIds.Select(ProspectRef.ForContact)).ToList();
        if (prospects.Count == 0)
        {
            Error("Select at least one prospect first.");
            return BackTo(input.ReturnUrl, nameof(Details), new { id = input.CadenceId });
        }

        var assignee = input.AssignedToId ?? UserId;
        if (assignee != UserId && !CanManage)
        {
            assignee = UserId;
        }

        await TryRunAsync(async () =>
        {
            var result = await engine.EnrollAsync(input.CadenceId, prospects, assignee);
            var msg = result.Enrolled == 1 ? "Added 1 prospect to the cadence." : $"Added {result.Enrolled} prospects to the cadence.";
            if (result.AlreadyInCadence > 0)
            {
                msg += $" {result.AlreadyInCadence} skipped because they're already in a cadence.";
            }

            if (result.Enrolled == 0)
            {
                Error(msg);
            }
            else
            {
                Success(msg);
            }
        });
        return BackTo(input.ReturnUrl, nameof(Details), new { id = input.CadenceId, tab = "members" });
    }

    [HttpPost]
    public async Task<IActionResult> PauseEnrollment(Guid id, string? returnUrl)
    {
        if (await TryRunAsync(() => engine.PauseAsync(id, UserId))) Success("Paused. No new steps will come due until you resume.");
        return BackOrHome(returnUrl);
    }

    [HttpPost]
    public async Task<IActionResult> ResumeEnrollment(Guid id, string? returnUrl)
    {
        if (await TryRunAsync(() => engine.ResumeAsync(id, UserId))) Success("Resumed.");
        return BackOrHome(returnUrl);
    }

    [HttpPost]
    public async Task<IActionResult> RemoveEnrollment(Guid id, string? returnUrl)
    {
        if (await TryRunAsync(() => engine.RemoveAsync(id, "Removed by user", UserId))) Success("Removed from the cadence.");
        return BackOrHome(returnUrl);
    }

    // ---- Helpers ----

    private Task<bool> HasLiveMembers(Guid id) =>
        db.CadenceEnrollments.AnyAsync(e => e.CadenceId == id && (e.Status == EnrollmentStatus.Active || e.Status == EnrollmentStatus.Paused));

    private async Task EnsureNoLiveMembers(Guid id, string what)
    {
        if (await HasLiveMembers(id))
        {
            throw new BusinessRuleException($"You can't {what} while prospects are in the cadence. Remove them first, or copy the cadence.");
        }
    }

    private static void EnsureEditable(Cadence cadence)
    {
        if (cadence.Status == CadenceStatus.Archived)
        {
            throw new BusinessRuleException("Archived cadences can't be changed.");
        }
    }

    private async Task ApplyStepAsync(StepForm f, CadenceStep step)
    {
        if (f.DelayDays is < 0 or > 90)
        {
            throw new BusinessRuleException("Use a delay of 0 to 90 business days.");
        }

        if (f.Type == StepType.Wait && f.DelayDays < 1)
        {
            throw new BusinessRuleException("A wait step needs at least 1 business day.");
        }

        Template? template = null;
        if (f.TemplateId is { } tid && f.Type is StepType.Email or StepType.Call or StepType.LinkedIn)
        {
            template = await db.Templates.FindAsync(tid) ?? throw new BusinessRuleException("That template no longer exists.");
            var expected = f.Type switch { StepType.Email => TemplateKind.Email, StepType.Call => TemplateKind.CallScript, _ => TemplateKind.LinkedInNote };
            if (template.Kind != expected)
            {
                throw new BusinessRuleException($"Pick a {expected.Label().ToLowerInvariant()} for a {f.Type.Label().ToLowerInvariant()} step.");
            }
        }

        if (f.Type == StepType.Email && template is null)
        {
            throw new BusinessRuleException("Pick an email template for an email step.");
        }

        if (f.Type == StepType.Task && string.IsNullOrWhiteSpace(f.Instructions))
        {
            throw new BusinessRuleException("Write instructions for the task step.");
        }

        step.Type = f.Type;
        step.DelayDays = f.DelayDays;
        step.Priority = f.Type == StepType.Wait ? StepPriority.Normal : f.Priority;
        step.TemplateId = template?.Id;
        step.AutoSend = f.Type == StepType.Email && f.AutoSend;
        step.LinkedInAction = f.Type == StepType.LinkedIn ? f.LinkedInAction ?? LinkedInAction.ConnectionRequest : null;
        step.Instructions = f.Type == StepType.Wait ? null : Clean(f.Instructions);
        step.Name = Clean(f.Name) ?? f.Type switch
        {
            StepType.Email => template!.Name,
            StepType.Call => template?.Name ?? "Call",
            StepType.LinkedIn => step.LinkedInAction!.Value.Label(),
            StepType.Wait => $"Wait {f.DelayDays} business day{(f.DelayDays == 1 ? "" : "s")}",
            _ => "Task",
        };
        if (step.Name.Length > 200) step.Name = step.Name[..200];
    }

    /// <summary>Replaces a step's branches from the form. Only later steps can be targets.</summary>
    private async Task ApplyBranchesAsync(CadenceStep step, Dictionary<string, string>? form)
    {
        var existing = await db.StepBranches.Where(b => b.CadenceStepId == step.Id).ToListAsync();
        db.StepBranches.RemoveRange(existing);

        var outcomes = CadenceStep.BranchOutcomes(step.Type);
        if (form is null || outcomes.Count == 0) return;

        var later = await db.CadenceSteps.Where(s => s.CadenceId == step.CadenceId && s.Order > step.Order)
            .Select(s => s.Id).ToListAsync();
        foreach (var outcome in outcomes)
        {
            if (!form.TryGetValue(outcome.ToString(), out var choice) || string.IsNullOrWhiteSpace(choice) || choice == "next") continue;

            if (choice == "end")
            {
                db.StepBranches.Add(new StepBranch { CadenceStepId = step.Id, Outcome = outcome, Action = BranchAction.EndCadence });
            }
            else if (Guid.TryParse(choice, out var target) && later.Contains(target))
            {
                db.StepBranches.Add(new StepBranch { CadenceStepId = step.Id, Outcome = outcome, Action = BranchAction.GoToStep, TargetStepId = target });
            }
            else
            {
                throw new BusinessRuleException("A branch can only go to a later step. Pick a later step or \"End the cadence\".");
            }
        }
    }

    /// <summary>After a reorder, drops branches whose target is no longer after their step.</summary>
    private async Task<int> PruneBackwardBranchesAsync(Cadence cadence)
    {
        var orders = cadence.Steps.ToDictionary(s => s.Id, s => s.Order);
        var ids = orders.Keys.ToList();
        var bad = (await db.StepBranches.Where(b => ids.Contains(b.CadenceStepId) && b.Action == BranchAction.GoToStep).ToListAsync())
            .Where(b => b.TargetStepId is not { } t || !orders.TryGetValue(t, out var to) || to <= orders[b.CadenceStepId])
            .ToList();
        db.StepBranches.RemoveRange(bad);
        await db.SaveChangesAsync();
        return bad.Count;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
