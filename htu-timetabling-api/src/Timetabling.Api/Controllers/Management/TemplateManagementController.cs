using Microsoft.AspNetCore.Authorization;
using Timetabling.Api.Auth;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Api.Controllers.Management;

/// <summary>
/// Constraint templates (FE-08; FR-017, FR-054, D-26, D-28): copy, rename, delete, set the default, and edit the
/// soft-goal weights and enabled flags. Hard rules (§10) are always enforced and cannot be disabled. The list is
/// <c>GET /api/templates</c>.
/// </summary>
[Authorize(Policy = Policies.AdminOrDean)]
[ApiController]
[Route("api/templates")]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ManagementResults.ProblemJson)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, ManagementResults.ProblemJson)]
public class TemplateManagementController(TimetablingDbContext db) : ControllerBase
{
    /// <summary>Off for the 27-12-2026 delivery and not evaluated; future work (D-47). The frontend hides it.</summary>
    public const string FutureWorkRule = "SC-021";

    public sealed record TemplateNameRequest([Required, StringLength(200)] string Name);

    /// <summary>One rule's new state. <c>Weight</c> only for soft rules (D-26); null keeps the current weight.</summary>
    public sealed record RuleChange([Required, StringLength(20)] string RuleId, [Required] bool? Enabled, [Range(0, int.MaxValue)] int? Weight);

    /// <summary>The rules to change; rules not listed stay as they are. All changes are saved together or not at all.</summary>
    public sealed record RuleChangesRequest([Required, MinLength(1)] List<RuleChange> Rules);

    /// <summary><c>IsHard</c>: a hard rule of §10 (always enabled, no weight).</summary>
    public sealed record RuleSettingDto(string RuleId, bool IsHard, bool Enabled, int? Weight);

    public sealed record TemplateDetailDto(int Id, string Name, bool IsDefault, int RunCount, List<RuleSettingDto> Rules);

    public static bool IsHard(string ruleId) => ruleId.StartsWith("HC-", StringComparison.Ordinal);

    [ProducesResponseType(StatusCodes.Status200OK)]
    [HttpGet("{id:int}")]
    public async Task<ActionResult<TemplateDetailDto>> Get(int id, CancellationToken ct) =>
        await LoadAsync(id, ct) is { } dto ? dto : NotFound();

    /// <summary>Copies a template with all its rule settings under a new name (FR-054). The copy is not the default.</summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpPost("{id:int}/copy")]
    [ProducesResponseType<TemplateDetailDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<TemplateDetailDto>> Copy(int id, TemplateNameRequest request, CancellationToken ct)
    {
        var source = await db.ConstraintTemplates.AsNoTracking().Include(t => t.Rules).SingleOrDefaultAsync(t => t.Id == id, ct);
        if (source is null) return NotFound();
        var name = request.Name.Trim();
        if (await NameTakenAsync(name, null, ct)) return this.ConflictProblem($"A template named '{name}' already exists.");

        var copy = new ConstraintTemplate
        {
            Name = name, IsDefault = false,
            Rules = source.Rules.Select(r => new RuleSetting { RuleId = r.RuleId, Enabled = r.Enabled, Weight = r.Weight }).ToList(),
        };
        db.ConstraintTemplates.Add(copy);
        if (await SaveAsync(name, ct) is { } conflict) return conflict;
        return CreatedAtAction(nameof(Get), new { id = copy.Id }, await LoadAsync(copy.Id, ct));
    }

    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.Admin)]
    [HttpPut("{id:int}/name")]
    public async Task<ActionResult<TemplateDetailDto>> Rename(int id, TemplateNameRequest request, CancellationToken ct)
    {
        var template = await db.ConstraintTemplates.FindAsync([id], ct);
        if (template is null) return NotFound();
        var name = request.Name.Trim();
        if (await NameTakenAsync(name, id, ct)) return this.ConflictProblem($"A template named '{name}' already exists.");
        template.Name = name;
        if (await SaveAsync(name, ct) is { } conflict) return conflict;
        return await LoadAsync(id, ct) is { } dto ? dto : NotFound();
    }

    /// <summary>
    /// Deletes a template. The default template is never deleted; a template that runs used is kept too, because each
    /// run records its template (FR-054).
    /// </summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpDelete("{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var template = await db.ConstraintTemplates.FindAsync([id], ct);
        if (template is null) return NotFound();
        if (template.IsDefault)
            return this.ConflictProblem("The default template cannot be deleted. Make another template the default first.");
        var runs = await db.Runs.CountAsync(r => r.TemplateId == id, ct);
        if (runs > 0)
            return this.ConflictProblem($"{runs} optimisation run(s) used this template, and each run records its template (FR-054). Rename it instead.");
        db.ConstraintTemplates.Remove(template);                  // rule settings cascade
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Makes this template the default: runs and evaluations without a template use it (FR-054).</summary>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.Admin)]
    [HttpPost("{id:int}/default")]
    public async Task<ActionResult<TemplateDetailDto>> SetDefault(int id, CancellationToken ct)
    {
        if (!await db.ConstraintTemplates.AnyAsync(t => t.Id == id, ct)) return NotFound();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.ConstraintTemplates.Where(t => t.IsDefault && t.Id != id).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsDefault, false), ct);
        await db.ConstraintTemplates.Where(t => t.Id == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsDefault, true), ct);
        await tx.CommitAsync(ct);
        return await LoadAsync(id, ct) is { } dto ? dto : NotFound();
    }

    /// <summary>
    /// Edits soft-goal weights and enabled flags (FR-017, D-26). Hard rules (§10) stay enabled and take no weight;
    /// SC-021 stays off (D-47).
    /// </summary>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.Admin)]
    [HttpPut("{id:int}/rules")]
    public async Task<ActionResult<TemplateDetailDto>> UpdateRules(int id, RuleChangesRequest request, CancellationToken ct)
    {
        var template = await db.ConstraintTemplates.Include(t => t.Rules).SingleOrDefaultAsync(t => t.Id == id, ct);
        if (template is null) return NotFound();

        var settings = template.Rules.ToDictionary(r => r.RuleId);
        for (var i = 0; i < request.Rules.Count; i++)
        {
            var ruleId = request.Rules[i].RuleId.Trim();
            if (!settings.ContainsKey(ruleId))
                ModelState.AddModelError($"Rules[{i}].RuleId", $"{ruleId} is not a rule of this template.");
            else if (request.Rules.Take(i).Any(r => r.RuleId.Trim() == ruleId))
                ModelState.AddModelError($"Rules[{i}].RuleId", $"{ruleId} is listed twice.");
        }
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        for (var i = 0; i < request.Rules.Count; i++)
        {
            var change = request.Rules[i];
            var ruleId = change.RuleId.Trim();
            if (IsHard(ruleId) && change.Enabled == false)      // §10: a confirmed hard rule is always enforced
                return this.RuleViolation(ruleId, $"Rules[{i}].Enabled", $"{ruleId} is a hard rule (§10) and cannot be disabled.");
            if (IsHard(ruleId) && change.Weight is not null)
                return this.RuleViolation(ruleId, $"Rules[{i}].Weight", $"{ruleId} is a hard rule (§10) and has no weight.");
            if (ruleId == FutureWorkRule && change.Enabled == true)
                return this.RuleViolation(ruleId, $"Rules[{i}].Enabled", $"{ruleId} is future work for the 27-12-2026 delivery and stays off (D-47).");
        }

        foreach (var change in request.Rules)
        {
            var setting = settings[change.RuleId.Trim()];
            setting.Enabled = change.Enabled!.Value;
            if (change.Weight is { } w) setting.Weight = w;     // D-26: editable before each run
        }
        await db.SaveChangesAsync(ct);
        return await LoadAsync(id, ct) is { } dto ? dto : NotFound();
    }

    private async Task<bool> NameTakenAsync(string name, int? self, CancellationToken ct)
    {
        var lower = name.ToLower();
        return await db.ConstraintTemplates.AnyAsync(t => t.Id != self && t.Name.ToLower() == lower, ct);
    }

    private async Task<ObjectResult?> SaveAsync(string name, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateException e) when (e.IsUniqueViolation())
        {
            return this.ConflictProblem($"A template named '{name}' already exists.");
        }
    }

    private async Task<TemplateDetailDto?> LoadAsync(int id, CancellationToken ct)
    {
        var t = await db.ConstraintTemplates.AsNoTracking().Include(x => x.Rules).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return null;
        var runs = await db.Runs.CountAsync(r => r.TemplateId == id, ct);
        return new TemplateDetailDto(t.Id, t.Name, t.IsDefault, runs,
            t.Rules.OrderBy(r => IsHard(r.RuleId) ? 0 : 1).ThenBy(r => r.RuleId)
                .Select(r => new RuleSettingDto(r.RuleId, IsHard(r.RuleId), r.Enabled, r.Weight)).ToList());
    }
}
