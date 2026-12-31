using Microsoft.AspNetCore.Authorization;
using Timetabling.Api.Auth;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Model;
using static Timetabling.Api.Controllers.VersionsController;

namespace Timetabling.Api.Controllers;

/// <summary>
/// Manual adjustment of one section in a version, with immediate re-validation by the shared evaluator (FR-036,
/// FR-032, NFR-006), and its locks (FR-035, HC-014, D-27). A move sets the section's time (day pattern + start slot),
/// hall and instructor and its three lock flags; <c>validate</c> scores the same change without saving it, for
/// drag-and-drop previews. Values outside the section's domain return 422 with the rule ID (NFR-014). Locks bind
/// optimisation (HC-014), not the administrator: a move may change a locked value and set the locks it wants.
/// Only Draft versions that are not the imported draft can be edited (D-50); others return 409.
/// </summary>
[Authorize(Policy = Policies.Admin)]
[ApiController]
[Route("api/versions/{versionId:guid}/assignments/{sectionId:int}")]
public class AssignmentEditsController(TimetablingDbContext db) : ControllerBase
{
    /// <summary>
    /// The section's complete new state (a PUT replaces all of it). <c>HallId</c> null = no hall (online sections only,
    /// HC-028, and placeholders without an assigned hall, HC-029); <c>InstructorId</c> null = unassigned (FR-058).
    /// <c>SessionSlot</c>: needed for Bootcamp, the slot of its 1-hour session (HC-027); leave it out for every other section.
    /// </summary>
    public sealed record AssignmentChangeRequest(
        [Required] int? DayPatternId,
        [Required] int? StartSlot,
        int? HallId,
        int? InstructorId,
        [Required] bool? LockTime,
        [Required] bool? LockHall,
        [Required] bool? LockInstructor,
        int? SessionSlot = null);

    /// <summary>Lock flags only (FR-035).</summary>
    public sealed record LockRequest([Required] bool? LockTime, [Required] bool? LockHall, [Required] bool? LockInstructor);

    public sealed record EvaluationSummaryDto(bool IsFeasible, int HardViolationCount, long SoftPenalty, int UnassignedCount);

    /// <summary>
    /// The evaluator's verdict on a change (NFR-006, NFR-014): the whole version after it, the totals before it, the
    /// soft-penalty change (after − before; negative = better) and the hard violations it creates or removes.
    /// </summary>
    public sealed record ChangeResultDto(
        bool Saved, AssignmentDto Assignment, EvaluationSummaryDto Before, EvaluationDto After, long SoftPenaltyChange,
        List<ViolationDto> NewHardViolations, List<ViolationDto> ResolvedHardViolations);

    /// <summary>A 422 rule problem: each value outside the section's domain with its rule ID.</summary>
    public sealed record RuleProblemDto(string RuleId, string Message);

    /// <summary>Moves a section and/or sets its locks, then re-validates the version (FR-036, FR-035).</summary>
    [HttpPut]
    [ProducesResponseType<ChangeResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    public Task<ActionResult<ChangeResultDto>> Move(Guid versionId, int sectionId, AssignmentChangeRequest request,
        [FromQuery] int? templateId, CancellationToken ct) => ChangeAsync(versionId, sectionId, request, templateId, save: true, ct);

    /// <summary>Scores the change without saving it ("what if", FR-036): same checks and result as the move.</summary>
    [HttpPost("validate")]
    [ProducesResponseType<ChangeResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    public Task<ActionResult<ChangeResultDto>> Validate(Guid versionId, int sectionId, AssignmentChangeRequest request,
        [FromQuery] int? templateId, CancellationToken ct) => ChangeAsync(versionId, sectionId, request, templateId, save: false, ct);

    /// <summary>
    /// Sets or clears the section's locks without moving it (FR-035). Locks do not change the evaluation: they bind
    /// later optimisation runs from this version (HC-014, FR-034).
    /// </summary>
    [HttpPut("locks")]
    [ProducesResponseType<AssignmentDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<ActionResult<AssignmentDto>> SetLocks(Guid versionId, int sectionId, LockRequest request, CancellationToken ct)
    {
        await using var tx = await db.BeginEditAsync(versionId, ct);   // the version cannot be submitted meanwhile (D-51)
        var version = await db.TimetableVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == versionId, ct);
        if (version is null) return NotFound();
        if (EditBlock(version) is { } blocked) return blocked;
        var a = await db.Assignments.SingleOrDefaultAsync(x => x.VersionId == versionId && x.SectionId == sectionId, ct);
        if (a is null) return SectionNotInVersion(sectionId);

        a.LockTime = request.LockTime!.Value;
        a.LockHall = request.LockHall!.Value;
        a.LockInstructor = request.LockInstructor!.Value;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await ToDtoAsync(a, ct);
    }

    private async Task<ActionResult<ChangeResultDto>> ChangeAsync(Guid versionId, int sectionId, AssignmentChangeRequest r,
        int? templateId, bool save, CancellationToken ct)
    {
        await using var tx = save ? await db.BeginEditAsync(versionId, ct) : null;   // the version cannot be submitted meanwhile (D-51)
        var version = await db.TimetableVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == versionId, ct);
        if (version is null) return NotFound();
        if (EditBlock(version) is { } blocked) return blocked;
        var a = await db.Assignments.SingleOrDefaultAsync(x => x.VersionId == versionId && x.SectionId == sectionId, ct);
        if (a is null) return SectionNotInVersion(sectionId);
        if (templateId is { } tid && !await db.ConstraintTemplates.AnyAsync(t => t.Id == tid, ct))
            ModelState.AddModelError("templateId", $"Template {tid} does not exist.");

        // Unknown or inactive references are request errors (400); values the rules exclude are 422 below.
        var builder = new ProblemInstanceBuilder(db);
        var instance = await builder.BuildForVersionAsync(version.TermId, templateId is { } t2 && ModelState.IsValid ? t2 : null, versionId, ct);
        if (instance.Patterns.All(p => p.Id != r.DayPatternId))
            ModelState.AddModelError(nameof(r.DayPatternId), $"Day pattern {r.DayPatternId} does not exist.");
        if (r.HallId is { } h && instance.Halls.All(x => x.Id != h))
            ModelState.AddModelError(nameof(r.HallId), $"Hall {h} does not exist or is not active.");
        if (r.InstructorId is { } i && instance.Instructors.All(x => x.Id != i))
            ModelState.AddModelError(nameof(r.InstructorId), $"Instructor {i} does not exist or is not active in this term.");
        var section = instance.Sections.SingleOrDefault(s => s.Id == sectionId);
        if (section is null) ModelState.AddModelError(nameof(sectionId), $"Section {sectionId} is not offered and timetabled in this term (HC-026).");
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        // The section's domain (shared with CP-SAT and the GA): HC-012/HC-013, HC-004, HC-021…HC-023, HC-028, HC-009; for a
        // placeholder HC-027, HC-029 and its agreed time (HC-014).
        var course = instance.Courses.Single(c => c.Id == section!.CourseId);
        var problems = Domains.CheckTime(instance, section!, course, new StartOption(r.DayPatternId!.Value, r.StartSlot!.Value, r.SessionSlot))
            .Concat(Domains.CheckHall(instance, section!, course, r.HallId))
            .Concat(Domains.CheckInstructor(instance, course, r.InstructorId))
            .ToList();
        if (problems.Count > 0)
        {
            var pd = ProblemDetailsFactory.CreateProblemDetails(HttpContext, StatusCodes.Status422UnprocessableEntity,
                title: $"The change breaks {problems[0].RuleId}.",
                detail: string.Join(" ", problems.Select(p => $"{p.RuleId}: {p.Message}")));
            pd.Extensions["ruleId"] = problems[0].RuleId;
            pd.Extensions["violations"] = problems.Select(p => new RuleProblemDto(p.RuleId, p.Message)).ToList();
            return new ObjectResult(pd) { StatusCode = pd.Status, ContentTypes = { "application/problem+json" } };
        }

        // Re-validation (FR-036): the whole version before and after, by the shared evaluator (NFR-006).
        var current = await builder.LoadVersionAsync(versionId, ct);
        var proposed = new Placement(sectionId, r.DayPatternId.Value, r.StartSlot.Value, r.HallId, r.InstructorId, r.SessionSlot);
        var after = new Timetable(current.Placements.Select(p => p.SectionId == sectionId ? proposed : p).ToList());
        var evaluator = Evaluator.Default();
        var b = evaluator.Evaluate(instance, current);
        var e = evaluator.Evaluate(instance, after);

        a.DayPatternId = proposed.PatternId;
        a.StartSlot = proposed.StartSlot;
        a.SessionSlot = proposed.SessionSlot;
        a.HallId = proposed.HallId;
        a.InstructorId = proposed.InstructorId;
        a.LockTime = r.LockTime!.Value;
        a.LockHall = r.LockHall!.Value;
        a.LockInstructor = r.LockInstructor!.Value;
        if (tx is not null)   // validate: the tracked change is discarded with the request
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        static string Key(Violation v) => $"{v.RuleId}|{string.Join(",", v.SectionIds.Order())}|{v.InstructorId}|{v.HallId}";
        var beforeKeys = b.HardViolations.Select(Key).ToHashSet();
        var afterKeys = e.HardViolations.Select(Key).ToHashSet();
        return new ChangeResultDto(save, await ToDtoAsync(a, ct),
            new EvaluationSummaryDto(b.IsFeasible, b.HardViolations.Count, b.SoftPenalty, b.UnassignedSectionIds.Count),
            ToEvaluationDto(e), e.SoftPenalty - b.SoftPenalty,
            e.HardViolations.Where(v => !beforeKeys.Contains(Key(v))).Select(ToViolationDto).ToList(),
            b.HardViolations.Where(v => !afterKeys.Contains(Key(v))).Select(ToViolationDto).ToList());
    }

    /// <summary>
    /// D-50 (BR-15): moves and locks change Draft versions only, and never the imported manual draft (the benchmark
    /// baseline). Anything else is 409; edit a copy instead (<c>POST /api/versions/{id}/copy</c>).
    /// </summary>
    private ActionResult? EditBlock(TimetableVersion version)
    {
        string? why = version.Origin == Domain.VersionOrigin.Import ? "it is the imported manual draft"
            : version.Status != Domain.VersionStatus.Draft ? $"its status is {version.Status}, not Draft"
            : null;
        if (why is null) return null;
        var pd = ProblemDetailsFactory.CreateProblemDetails(HttpContext, StatusCodes.Status409Conflict,
            title: "This version cannot be edited.",
            detail: $"Version '{version.Name}' cannot be edited because {why}. Only Draft versions can be edited (D-50). " +
                    "Use 'Copy as Manual draft' and edit the copy.");
        return new ObjectResult(pd) { StatusCode = pd.Status, ContentTypes = { "application/problem+json" } };
    }

    private NotFoundObjectResult SectionNotInVersion(int sectionId) =>
        NotFound(ProblemDetailsFactory.CreateProblemDetails(HttpContext, StatusCodes.Status404NotFound,
            title: "Section not in this version.", detail: $"Section {sectionId} has no assignment in this version."));

    private async Task<AssignmentDto> ToDtoAsync(Assignment a, CancellationToken ct)
    {
        var info = await db.Sections.AsNoTracking().Where(s => s.Id == a.SectionId)
            .Join(db.Offerings, s => s.OfferingId, o => o.Id, (s, o) => new { s.Number, o.CourseGroupId, o.CourseGroup!.Label, o.CourseGroup.MeetingSlots, o.CourseGroup.IsPlaceholder })
            .SingleAsync(ct);
        return new AssignmentDto(a.Id, a.SectionId, info.CourseGroupId, info.Label, info.Number, a.DayPatternId, a.StartSlot,
            info.MeetingSlots, a.HallId, a.InstructorId, a.LockTime, a.LockHall, a.LockInstructor, a.SessionSlot, info.IsPlaceholder);
    }
}
