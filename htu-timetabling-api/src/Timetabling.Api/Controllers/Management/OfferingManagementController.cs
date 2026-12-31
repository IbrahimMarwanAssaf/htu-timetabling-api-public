using Microsoft.AspNetCore.Authorization;
using Timetabling.Api.Auth;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import;

namespace Timetabling.Api.Controllers.Management;

/// <summary>
/// The Offering screen per term (FE-07; FR-012, FR-050, D-11): add or remove a course group and set its number of
/// sections. Opening and cancelling sections are the administrator's decisions (D-11). A section that a timetable
/// version uses is never deleted: deleting it would silently remove its assignment from that version, so the
/// request is refused with 409 and the versions are named. The list is <c>GET /api/offerings/{termId}</c>.
/// </summary>
[Authorize(Policy = Policies.AdminOrDean)]
[ApiController]
[Route("api/offerings")]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ManagementResults.ProblemJson)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
public class OfferingManagementController(TimetablingDbContext db) : ControllerBase
{
    /// <summary>Offers a course group in the term with sections numbered 1…<c>SectionCount</c>.</summary>
    public sealed record OfferingCreateRequest([Required] int? CourseGroupId, [Required, Range(1, int.MaxValue)] int? SectionCount);

    /// <summary>The new number of sections; to stop offering the course, delete the offering.</summary>
    public sealed record SectionCountRequest([Required, Range(1, int.MaxValue)] int? Count);

    public sealed record SectionDetailDto(int Id, int Number, int? PlanningSize, int CapacityOverride, string? SourceFile, string? SourceCell,
        OfferingsController.PlaceholderSectionDto? Placeholder, bool IsActive);

    /// <summary>
    /// <c>SectionLimit</c>: 22 Pearson / 24 other (D-20); a section's size is its planning size or this limit (D-11).
    /// <c>IsPlaceholder</c> and the sections' <c>Placeholder</c> are the same as in the list (HC-029, FR-056).
    /// </summary>
    public sealed record OfferingDetailDto(int Id, int TermId, int CourseGroupId, string Label, string Title, int SectionLimit, List<SectionDetailDto> Sections,
        bool IsPlaceholder);

    public sealed record UncoveredCourseDto(int OfferingId, int CourseGroupId, string Label, string Title, int SectionCount);

    /// <summary>
    /// <c>HasEligibility</c> is false when no eligible courses were ever stored for the term (an imported past term);
    /// <c>Courses</c> is then empty, because the list would name every course and say nothing (D-61).
    /// </summary>
    public sealed record UncoveredCoursesDto(bool HasEligibility, List<UncoveredCourseDto> Courses);

    /// <summary>
    /// The offered courses that no instructor may teach in this term (FR-050, D-61, HC-009). Only instructors who can
    /// teach in the term count, the same as in ProblemInstanceBuilder: active ones, and in Summer those available in Summer (D-22). Courses outside the
    /// timetable (HC-026) are left out, and so are placeholders, which never have an SCI instructor (HC-029).
    /// </summary>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [HttpGet("{termId:int}/without-instructors")]
    public async Task<ActionResult<UncoveredCoursesDto>> GetWithoutInstructors(int termId, CancellationToken ct)
    {
        var term = await db.Terms.FindAsync([termId], ct);
        if (term is null) return NotFound();
        if (!await db.Eligibilities.AnyAsync(e => e.TermId == termId || e.TermId == null, ct)) return new UncoveredCoursesDto(false, []);
        var summer = term.Kind == TermKind.Summer;
        var courses = await db.Offerings.AsNoTracking()
            .Where(o => o.TermId == termId && o.CourseGroup!.IsTimetabled && !o.CourseGroup.IsPlaceholder && o.Sections.Any(s => s.IsActive))   // D-83
            .Where(o => !db.Eligibilities.Any(e => e.CourseGroupId == o.CourseGroupId && (e.TermId == termId || e.TermId == null)
                                                   && e.Instructor!.IsActive && (!summer || e.Instructor.AvailableInSummer)))
            .OrderBy(o => o.CourseGroup!.Label)
            .Select(o => new UncoveredCourseDto(o.Id, o.CourseGroupId, o.CourseGroup!.Label, o.CourseGroup.Title, o.Sections.Count(s => s.IsActive)))
            .ToListAsync(ct);
        return new UncoveredCoursesDto(true, courses);
    }

    [ProducesResponseType(StatusCodes.Status200OK)]
    [HttpGet("{termId:int}/{courseGroupId:int}")]
    public async Task<ActionResult<OfferingDetailDto>> Get(int termId, int courseGroupId, CancellationToken ct) =>
        await LoadAsync(termId, courseGroupId, ct) is { } dto ? dto : NotFound();

    [Authorize(Policy = Policies.Admin)]
    [HttpPost("{termId:int}")]
    [ProducesResponseType<OfferingDetailDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<OfferingDetailDto>> Add(int termId, OfferingCreateRequest request, CancellationToken ct)
    {
        if (!await db.Terms.AnyAsync(t => t.Id == termId, ct)) return NotFound();
        if (!await db.CourseGroups.AnyAsync(g => g.Id == request.CourseGroupId, ct))
        {
            ModelState.AddModelError(nameof(request.CourseGroupId), $"Course group {request.CourseGroupId} does not exist.");
            return ValidationProblem(ModelState);
        }
        if (await db.Offerings.AnyAsync(o => o.TermId == termId && o.CourseGroupId == request.CourseGroupId, ct))
            return this.ConflictProblem("The course group is already offered in this term; change its number of sections instead.");

        var offering = new Offering
        {
            TermId = termId, CourseGroupId = request.CourseGroupId!.Value,
            Sections = Enumerable.Range(1, request.SectionCount!.Value).Select(n => new Section { Number = n }).ToList(),
        };
        db.Offerings.Add(offering);
        await RemovalRecords.AddedAsync(db, RemovedItemKind.PlaceholderOffering, offering.CourseGroupId, termId: termId, ct: ct);   // only a placeholder has one
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.IsUniqueViolation())
        {
            return this.ConflictProblem("The course group is already offered in this term.");
        }
        return CreatedAtAction(nameof(Get), new { termId, courseGroupId = offering.CourseGroupId }, await LoadAsync(termId, offering.CourseGroupId, ct));
    }

    /// <summary>Stops offering the course group in the term. Refused (409) while a timetable version uses one of its sections.</summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpDelete("{termId:int}/{courseGroupId:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Remove(int termId, int courseGroupId, CancellationToken ct)
    {
        var offering = await db.Offerings.Include(o => o.Sections).SingleOrDefaultAsync(o => o.TermId == termId && o.CourseGroupId == courseGroupId, ct);
        if (offering is null) return NotFound();
        if (await UsedSectionsProblemAsync(offering.Sections, ct) is { } problem) return problem;
        db.Offerings.Remove(offering);                            // sections cascade
        // FR-056, D-52: running the placeholder file again must not bring it back.
        if (await db.CourseGroups.AnyAsync(g => g.Id == courseGroupId && g.IsPlaceholder, ct))
            await RemovalRecords.RemovedAsync(db, RemovedItemKind.PlaceholderOffering, courseGroupId, termId: termId, by: User.Identity?.Name, ct: ct);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>
    /// Sets the number of sections: new sections get the next numbers; removing takes the highest-numbered sections
    /// first, and is refused (409) if a timetable version uses one of them (D-11). The number counts deactivated sections too
    /// (D-83): they still exist and keep their number.
    /// </summary>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.Admin)]
    [HttpPut("{termId:int}/{courseGroupId:int}/section-count")]
    public async Task<ActionResult<OfferingDetailDto>> SetSectionCount(int termId, int courseGroupId, SectionCountRequest request, CancellationToken ct)
    {
        var offering = await db.Offerings.Include(o => o.Sections).SingleOrDefaultAsync(o => o.TermId == termId && o.CourseGroupId == courseGroupId, ct);
        if (offering is null) return NotFound();
        var target = request.Count!.Value;
        var current = offering.Sections.Count;
        if (target > current)
        {
            var next = offering.Sections.Select(s => s.Number).DefaultIfEmpty(0).Max();
            for (var i = current; i < target; i++) offering.Sections.Add(new Section { Number = ++next });
        }
        else if (target < current)
        {
            var remove = offering.Sections.OrderByDescending(s => s.Number).Take(current - target).ToList();
            if (await UsedSectionsProblemAsync(remove, ct) is { } problem) return problem;
            db.Sections.RemoveRange(remove);
        }
        await db.SaveChangesAsync(ct);
        return await LoadAsync(termId, courseGroupId, ct) is { } dto ? dto : NotFound();
    }

    /// <summary>409 naming the versions that use any of these sections, or null if none does.</summary>
    private async Task<ObjectResult?> UsedSectionsProblemAsync(IReadOnlyCollection<Section> sections, CancellationToken ct)
    {
        var ids = sections.Select(s => s.Id).ToList();
        var used = await db.Assignments.AsNoTracking().Where(a => ids.Contains(a.SectionId))
            .Join(db.TimetableVersions, a => a.VersionId, v => v.Id, (a, v) => new { a.SectionId, v.Name, v.Origin })
            .ToListAsync(ct);
        if (used.Count == 0) return null;
        var numbers = sections.Where(s => used.Any(u => u.SectionId == s.Id)).Select(s => s.Number).Order();
        var versions = used.Select(u => $"'{u.Name}' ({u.Origin})").Distinct().Order().ToList();
        return this.ConflictProblem(
            $"Section(s) {string.Join(", ", numbers)} are used by {versions.Count} timetable version(s): {string.Join(", ", versions)}. " +
            "Sections used by a version are not deleted, so that the version stays complete. Deactivate them instead (D-52).");
    }

    private async Task<OfferingDetailDto?> LoadAsync(int termId, int courseGroupId, CancellationToken ct) =>
        await db.Offerings.AsNoTracking().Where(o => o.TermId == termId && o.CourseGroupId == courseGroupId)
            .Select(o => new OfferingDetailDto(o.Id, o.TermId, o.CourseGroupId, o.CourseGroup!.Label, o.CourseGroup.Title, o.CourseGroup.SectionLimit,
                o.Sections.OrderBy(s => s.Number).Select(s => new SectionDetailDto(s.Id, s.Number, s.PlanningSize, s.CapacityOverride,
                    s.Provenance == null ? null : s.Provenance.SourceFile,
                    s.Provenance == null ? null : s.Provenance.SourceCell,
                    s.Placeholder == null ? null : new OfferingsController.PlaceholderSectionDto(s.Placeholder.DayPatternId, s.Placeholder.StartSlot, s.Placeholder.SessionSlot, s.Placeholder.HallId), s.IsActive)).ToList(),
                o.CourseGroup.IsPlaceholder))
            .SingleOrDefaultAsync(ct);
}

/// <summary>
/// One section's planning size, approved extra seats and active flag (FE-07; FR-050, FR-055, D-11, D-20, D-52, D-83, HC-011).
/// </summary>
[Authorize(Policy = Policies.AdminOrDean)]
[ApiController]
[Route("api/sections")]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ManagementResults.ProblemJson)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, ManagementResults.ProblemJson)]
public class SectionManagementController(TimetablingDbContext db) : ControllerBase
{
    /// <summary>Extra seats the administrator may approve for one section: +1 or +2 (D-20, HC-011).</summary>
    public const int MaxCapacityOverride = 2;

    /// <summary>
    /// <c>PlanningSize</c>: expected students; null = the course's section limit (D-11, D-20).
    /// <c>CapacityOverride</c>: 0, 1 or 2 extra seats (D-20).
    /// </summary>
    public sealed record SectionUpdateRequest([Range(1, int.MaxValue)] int? PlanningSize, [Required] int? CapacityOverride);

    public sealed record SectionUpdatedDto(int Id, int OfferingId, int Number, int? PlanningSize, int CapacityOverride, int SectionLimit);

    /// <summary>
    /// Deactivates a section (FR-050, D-52, D-83), for example one that is cancelled while a version uses it. Versions that have it
    /// keep it and their figures; new runs, new terms and copies of versions leave it out, and a version that has it can't be
    /// submitted or published. Deactivating it again changes nothing.
    /// </summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpPost("{id:int}/deactivate")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> Deactivate(int id, CancellationToken ct) => SetActiveAsync(id, false, ct);

    /// <summary>
    /// Makes a deactivated section active again (D-83). A version made without it then reports it as not scheduled (HC-008),
    /// the same as for a section that is added to the offering.
    /// </summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpPost("{id:int}/reactivate")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public Task<IActionResult> Reactivate(int id, CancellationToken ct) => SetActiveAsync(id, true, ct);

    private async Task<IActionResult> SetActiveAsync(int id, bool active, CancellationToken ct) =>
        await db.Sections.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, active), ct) == 0 ? NotFound() : NoContent();

    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.Admin)]
    [HttpPut("{id:int}")]
    public async Task<ActionResult<SectionUpdatedDto>> Update(int id, SectionUpdateRequest request, CancellationToken ct)
    {
        var section = await db.Sections.FindAsync([id], ct);
        if (section is null) return NotFound();
        var course = await db.Offerings.Where(o => o.Id == section.OfferingId)
            .Select(o => new { o.CourseGroup!.SectionLimit, o.CourseGroup.IsPlaceholder }).SingleAsync(ct);
        var limit = course.SectionLimit;

        var extra = request.CapacityOverride!.Value;
        if (extra is < 0 or > MaxCapacityOverride)
            return this.RuleViolation("HC-011", nameof(request.CapacityOverride),
                $"The administrator may approve 0, +1 or +2 extra seats for a section (D-20), not {extra}.");
        // HC-029: the 22/24 limit is SCI's own, so a placeholder only has to fit in its assigned hall (HC-004).
        if (course.IsPlaceholder)
        {
            var hall = await db.PlaceholderEvents.Where(p => p.SectionId == id).Join(db.Halls, p => p.HallId, h => h.Id, (p, h) => new { h.Code, h.Capacity }).SingleOrDefaultAsync(ct);
            if (request.PlanningSize > hall?.Capacity)
                return this.RuleViolation("HC-004", nameof(request.PlanningSize), $"{request.PlanningSize} students don't fit in the assigned hall {hall.Code} ({hall.Capacity} seats).");
        }
        else if (request.PlanningSize is { } size && size > limit + extra)
            return this.RuleViolation("HC-011", nameof(request.PlanningSize),
                $"A planning size of {size} is above the section limit {limit}{(extra > 0 ? $" + {extra}" : "")} (D-20). " +
                "Open another section or approve extra seats (at most +2).");

        section.PlanningSize = request.PlanningSize;              // D-11
        section.CapacityOverride = extra;                         // D-20, FR-055
        await db.SaveChangesAsync(ct);
        return new SectionUpdatedDto(section.Id, section.OfferingId, section.Number, section.PlanningSize, section.CapacityOverride, limit);
    }
}
