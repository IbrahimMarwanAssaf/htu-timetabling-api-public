using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Auth;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using static Timetabling.Api.Controllers.ClashGroupsController;

namespace Timetabling.Api.Controllers.Management;

/// <summary>
/// Manual clash groups (FR-016, D-83): courses the administrator wants to keep free of clashes for a program and year
/// level, beside the groups generated from the study plans. They count exactly like generated groups in the terms where
/// their plan applies to that year (D-12, D-44; HC-024, SC-018, SC-019). The list is <c>GET /api/clash-groups</c>.
/// </summary>
[Authorize(Policy = Policies.Admin)]
[ApiController]
[Route("api/clash-groups")]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ManagementResults.ProblemJson)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
public partial class ClashGroupManagementController(TimetablingDbContext db) : ControllerBase
{
    public sealed record ClashGroupRequest(
        [Required, StringLength(200)] string Name, [Required] StudyProgram? Program, [Required] PlanVersion? Plan,
        [Required, Range(1, 4)] int? YearLevel, [Required] int[] CourseGroupIds, bool Confirm = false);

    [HttpPost]
    [ProducesResponseType(StatusCodes.Status201Created)]
    public async Task<ActionResult<ClashGroupDto>> Add(ClashGroupRequest request, CancellationToken ct)
    {
        await using var tx = await db.BeginSettingsChangeAsync(ct);
        if (await ProblemAsync(null, request, ct) is { } problem) return problem;
        var affected = await db.WithClashGroupAsync([(request.Plan!.Value, request.YearLevel!.Value)], request.CourseGroupIds, ct);
        if (await this.NeedsConfirmationAsync(affected, request.Confirm, ct) is { } conflict) return conflict;

        var group = new ClashGroup { IsManual = true };
        await FillAsync(group, request, ct);
        db.ClashGroups.Add(group);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Created((string?)null, ClashGroupDto.From(group));
    }

    [HttpPut("{id:int}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
    public async Task<ActionResult<ClashGroupDto>> Update(int id, ClashGroupRequest request, CancellationToken ct)
    {
        await using var tx = await db.BeginSettingsChangeAsync(ct);
        if (await FindAsync(id, ct) is not { } group) return NotFound();
        if (!group.IsManual) return Generated(group);
        if (await ProblemAsync(id, request, ct) is { } problem) return problem;

        var before = group.Courses.Select(c => c.Id).ToHashSet();
        var onlyRenamed = (group.Program, group.Plan, group.YearLevel) == (request.Program!.Value, request.Plan!.Value, request.YearLevel!.Value)
                          && before.SetEquals(request.CourseGroupIds);   // changes no score
        if (!onlyRenamed)
        {
            var affected = await db.WithClashGroupAsync(
                [(group.Plan, group.YearLevel), (request.Plan.Value, request.YearLevel.Value)], before.Concat(request.CourseGroupIds), ct);
            if (await this.NeedsConfirmationAsync(affected, request.Confirm, ct) is { } conflict) return conflict;
        }
        await FillAsync(group, request, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ClashGroupDto.From(group);
    }

    [HttpDelete("{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
    public async Task<IActionResult> Delete(int id, [FromQuery] bool confirm, CancellationToken ct)
    {
        await using var tx = await db.BeginSettingsChangeAsync(ct);
        if (await FindAsync(id, ct) is not { } group) return NotFound();
        if (!group.IsManual) return Generated(group);
        var affected = await db.WithClashGroupAsync([(group.Plan, group.YearLevel)], group.Courses.Select(c => c.Id), ct);
        if (await this.NeedsConfirmationAsync(affected, confirm, ct) is { } conflict) return conflict;
        db.ClashGroups.Remove(group);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }

    private Task<ClashGroup?> FindAsync(int id, CancellationToken ct) =>
        db.ClashGroups.Include(c => c.Courses).SingleOrDefaultAsync(c => c.Id == id, ct);

    private ObjectResult Generated(ClashGroup group) =>
        this.ConflictProblem($"{group.Name} is generated from the study plans. Change the plan of the program instead (FR-016, D-44).");

    private async Task FillAsync(ClashGroup group, ClashGroupRequest r, CancellationToken ct)
    {
        (group.Name, group.Program, group.Plan, group.YearLevel) = (r.Name.Trim(), r.Program!.Value, r.Plan!.Value, r.YearLevel!.Value);
        var courses = await db.CourseGroups.Where(g => r.CourseGroupIds.Contains(g.Id)).ToListAsync(ct);
        group.Courses.RemoveAll(c => !courses.Contains(c));
        group.Courses.AddRange(courses.Except(group.Courses).ToList());
    }

    private async Task<ObjectResult?> ProblemAsync(int? self, ClashGroupRequest r, CancellationToken ct)
    {
        var (name, ids) = (r.Name.Trim(), r.CourseGroupIds.Distinct().ToList());
        // The import and the placeholder file find generated groups by name.
        if (ReservedName().IsMatch(name))
            ModelState.AddModelError(nameof(r.Name), "Names such as 2022-CS-Y4 belong to the groups generated from the study plans. Choose another name.");
        if (!Enum.IsDefined(r.Program!.Value)) ModelState.AddModelError(nameof(r.Program), "Unknown program.");
        if (!Enum.IsDefined(r.Plan!.Value)) ModelState.AddModelError(nameof(r.Plan), "Plan must be Plan2022 or Plan2026 (D-12).");
        if (ids.Count < 2) ModelState.AddModelError(nameof(r.CourseGroupIds), "A clash group needs at least two courses.");
        var known = await db.CourseGroups.Where(g => ids.Contains(g.Id)).Select(g => g.Id).ToListAsync(ct);
        foreach (var missing in ids.Except(known)) ModelState.AddModelError(nameof(r.CourseGroupIds), $"Course {missing} does not exist.");
        if (!ModelState.IsValid) return (ObjectResult)ValidationProblem(ModelState);

        var lower = name.ToLower();
        return await db.ClashGroups.AnyAsync(c => c.Id != self && c.Name.ToLower() == lower, ct)
            ? this.ConflictProblem($"A clash group '{name}' already exists.") : null;
    }

    [GeneratedRegex(@"^\d{4}-[A-Z]+-Y\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedName();
}
