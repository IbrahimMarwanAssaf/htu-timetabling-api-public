using Microsoft.AspNetCore.Authorization;
using Timetabling.Api.Auth;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Identity;

namespace Timetabling.Api.Controllers;

/// <summary>
/// Instructors with rank, effective limits (§12.4, D-21, FR-055) and aliases (FR-051). With <c>termId</c>, also the
/// term's preferences (SC-001…SC-004) and eligible course groups by source (D-23).
/// </summary>
[Authorize(Policy = Policies.AdminOrDean)]
[ApiController]
[Route("api/instructors")]
public class InstructorsController(TimetablingDbContext db) : ControllerBase
{
    public sealed record PreferenceDto(int[] PreferredSlots, bool OkWithSaturday, PreferencePriority Priority);
    public sealed record EligibilityDto(int CourseGroupId, EligibilitySource Source);
    public sealed record InstructorDto(
        int Id, string Name, Rank Rank, bool IsActive, bool AvailableInSummer,
        int MaxSections, int MaxSubjects, int? MaxSectionsOverride, int? MaxSubjectsOverride, int? MinSectionsOverride,
        string[] Aliases, PreferenceDto? Preference, List<EligibilityDto>? Eligibility);

    [HttpGet]
    public async Task<ActionResult<List<InstructorDto>>> GetAll([FromQuery] int? termId, CancellationToken ct)
    {
        if (termId is not null && !await db.Terms.AnyAsync(t => t.Id == termId, ct)) return NotFound();

        var limits = await db.RankLimits.AsNoTracking().ToDictionaryAsync(r => r.Rank, ct);
        var instructors = await db.Instructors.AsNoTracking().Include(i => i.Aliases).OrderBy(i => i.Name).ToListAsync(ct);
        var prefs = termId is null ? new Dictionary<int, Domain.Entities.InstructorPreference>()
            : await db.InstructorPreferences.AsNoTracking().Where(p => p.TermId == termId).ToDictionaryAsync(p => p.InstructorId, ct);
        var elig = (termId is null ? []
                : await db.Eligibilities.AsNoTracking().Where(e => e.TermId == termId || e.TermId == null).ToListAsync(ct))
            .ToLookup(e => e.InstructorId);

        return instructors.Select(i => new InstructorDto(
            i.Id, i.Name, i.Rank, i.IsActive, i.AvailableInSummer,
            i.MaxSectionsOverride ?? limits[i.Rank].MaxSections, i.MaxSubjectsOverride ?? limits[i.Rank].MaxSubjects,
            i.MaxSectionsOverride, i.MaxSubjectsOverride, i.MinSectionsOverride,
            i.Aliases.Select(a => a.Alias).Order().ToArray(),
            prefs.TryGetValue(i.Id, out var p) ? new PreferenceDto([.. p.PreferredSlots], p.OkWithSaturday, p.Priority) : null,
            termId is null ? null : elig[i.Id].OrderBy(e => e.CourseGroupId).ThenBy(e => e.Source)
                .Select(e => new EligibilityDto(e.CourseGroupId, e.Source)).ToList()))
            .ToList();
    }
}

/// <summary>
/// Instructor names only, for showing a published timetable to every role (D-51, FR-002, FR-003, FR-049). Ranks,
/// preferences, limits and eligibility are internal and stay in <see cref="InstructorsController"/>.
/// </summary>
[Authorize(Policy = Policies.AllRoles)]
[ApiController]
[Route("api/instructor-names")]
public class InstructorNamesController(TimetablingDbContext db) : ControllerBase
{
    public sealed record InstructorNameDto(int Id, string Name);

    [HttpGet]
    public async Task<List<InstructorNameDto>> GetAll(CancellationToken ct) =>
        await db.Instructors.AsNoTracking().OrderBy(i => i.Name).Select(i => new InstructorNameDto(i.Id, i.Name)).ToListAsync(ct);
}

/// <summary>The courses offered in a term and their sections (Offering screen, D-11, FR-050).</summary>
[Authorize(Policy = Policies.AdminOrDean)]
[ApiController]
[Route("api/offerings")]
public class OfferingsController(TimetablingDbContext db) : ControllerBase
{
    /// <summary>A placeholder section: its agreed (locked) time and assigned hall; no time = the system proposes one (D-09, HC-029).</summary>
    public sealed record PlaceholderSectionDto(int? DayPatternId, int? StartSlot, int? SessionSlot, int? HallId);
    /// <summary><c>IsActive</c> false = deactivated: left out of new runs and new terms (D-52, D-83).</summary>
    public sealed record SectionDto(int Id, int Number, int? PlanningSize, int CapacityOverride, string? SourceFile, string? SourceCell,
        PlaceholderSectionDto? Placeholder, bool IsActive);
    /// <summary><c>IsPlaceholder</c>: a course of another school (HC-029, FR-056).</summary>
    public sealed record OfferingDto(int Id, int CourseGroupId, string Label, string Title, List<SectionDto> Sections, bool IsPlaceholder);

    [HttpGet("{termId:int}")]
    public async Task<ActionResult<List<OfferingDto>>> GetForTerm(int termId, CancellationToken ct)
    {
        if (!await db.Terms.AnyAsync(t => t.Id == termId, ct)) return NotFound();
        return await db.Offerings.AsNoTracking().Where(o => o.TermId == termId).OrderBy(o => o.CourseGroup!.Label)
            .Select(o => new OfferingDto(o.Id, o.CourseGroupId, o.CourseGroup!.Label, o.CourseGroup.Title,
                o.Sections.OrderBy(s => s.Number).Select(s => new SectionDto(s.Id, s.Number, s.PlanningSize, s.CapacityOverride,
                    s.Provenance == null ? null : s.Provenance.SourceFile,
                    s.Provenance == null ? null : s.Provenance.SourceCell,
                    s.Placeholder == null ? null : new PlaceholderSectionDto(s.Placeholder.DayPatternId, s.Placeholder.StartSlot, s.Placeholder.SessionSlot, s.Placeholder.HallId), s.IsActive)).ToList(),
                o.CourseGroup.IsPlaceholder))
            .ToListAsync(ct);
    }
}

/// <summary>
/// Timetable versions (FR-044, D-30) and their assignments (time, hall, instructor, locks). Every read goes through
/// <see cref="VersionVisibility.VisibleTo"/> (D-51): a version the role may not see is 404. Instructor and Student reach
/// only the version and its assignments; export, evaluation and acceptance are for the Admin and the Dean (D-57).
/// </summary>
[Authorize(Policy = Policies.AllRoles)]
[ApiController]
[Route("api/versions")]
public class VersionsController(TimetablingDbContext db) : ControllerBase
{
    /// <summary>
    /// <c>RunSeconds</c> is the solver wall time of the run that made the version (NFR-002, A6); null for imported or
    /// manual versions, and always null for Instructor and Student, because A6 is an acceptance figure (D-57).
    /// <c>FirstFeasibleSeconds</c> is that run's time to feasible (RPT-009), with the same visibility as <c>RunSeconds</c>.
    /// <c>CopiedFromVersionId</c> is the source of a "copy as Manual draft" (D-50). For Instructor and Student, <c>Name</c> is
    /// "&lt;term name&gt; timetable" and <c>RunId</c> and <c>CopiedFromVersionId</c> are null: they don't see how a version was made (D-77).
    /// </summary>
    public sealed record VersionDto(Guid Id, int TermId, string Name, VersionStatus Status, VersionOrigin Origin, DateTimeOffset CreatedAt, int Assignments,
        Guid? RunId, double? RunSeconds, double? FirstFeasibleSeconds, Guid? CopiedFromVersionId);

    /// <summary>Optional name of the copy; default "Copy of &lt;source name&gt;".</summary>
    public sealed record CopyVersionRequest([MaxLength(200)] string? Name);
    /// <summary>
    /// <c>SessionSlot</c>: the slot of the Bootcamp 1-hour session, on the <c>SessionDay</c> of its day pattern (HC-027); null
    /// for every other section. <c>IsPlaceholder</c>: taught by another school, so it has no instructor and isn't unassigned (HC-029).
    /// The lock flags are always false for Instructor and Student (D-77).
    /// </summary>
    public sealed record AssignmentDto(
        long Id, int SectionId, int CourseGroupId, string Label, int SectionNumber,
        int DayPatternId, int StartSlot, int Length, int? HallId, int? InstructorId,
        bool LockTime, bool LockHall, bool LockInstructor, int? SessionSlot, bool IsPlaceholder);

    [HttpGet]
    public async Task<List<VersionDto>> GetAll([FromQuery] int? termId, CancellationToken ct) =>
        await Dtos(db.TimetableVersions.AsNoTracking().VisibleTo(User).Where(v => termId == null || v.TermId == termId)
            .OrderByDescending(v => v.CreatedAt)).ToListAsync(ct);

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<VersionDto>> Get(Guid id, CancellationToken ct) =>
        await Dtos(db.TimetableVersions.AsNoTracking().VisibleTo(User).Where(v => v.Id == id)).SingleOrDefaultAsync(ct) is { } dto ? dto : NotFound();

    /// <summary>
    /// Admin and Dean see how a version was made; Instructor and Student don't (D-57, D-77): for them the name is
    /// "&lt;term&gt; timetable", the run and copied-from IDs are null and, in <see cref="GetAssignments"/>, the locks are false.
    /// </summary>
    private bool ShowsHowMade => User.IsInRole(AppRoles.Admin) || User.IsInRole(AppRoles.Dean);

    private IQueryable<VersionDto> Dtos(IQueryable<Domain.Entities.TimetableVersion> versions)
    {
        var show = ShowsHowMade;   // D-57, D-77
        return versions.Select(v => new VersionDto(v.Id, v.TermId,
            show ? v.Name : db.Terms.Where(t => t.Id == v.TermId).Select(t => t.Name).First() + " timetable",
            v.Status, v.Origin, v.CreatedAt, v.Assignments.Count,
            show ? v.RunId : null, !show || v.Run == null ? null : v.Run.WallSeconds,
            !show || v.Run == null ? null : v.Run.FirstFeasibleSeconds, show ? v.CopiedFromVersionId : null));
    }

    /// <summary>
    /// "Copy as Manual draft" (D-50): a new Draft version with origin Manual and all assignments, locks included, that
    /// records its source. Any version can be copied; only such Drafts can then be edited. Editing after publication
    /// (D-27) is copy, edit, then review → Dean → publish again (D-30). Sections that are deactivated now are left out of the
    /// copy (D-52, D-83), so a copy of a version with such a section can be submitted; the source version keeps them.
    /// </summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpPost("{id:guid}/copy")]
    [ProducesResponseType<VersionDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<ActionResult<VersionDto>> Copy(Guid id, CopyVersionRequest? request, CancellationToken ct)
    {
        var source = await db.TimetableVersions.AsNoTracking().Include(v => v.Assignments.Where(a => a.Section!.IsActive)).SingleOrDefaultAsync(v => v.Id == id, ct);
        if (source is null) return NotFound();
        var copy = new Domain.Entities.TimetableVersion
        {
            Id = Guid.NewGuid(), TermId = source.TermId, Status = VersionStatus.Draft, Origin = VersionOrigin.Manual,
            CreatedAt = DateTimeOffset.UtcNow, CopiedFromVersionId = source.Id,
            Name = string.IsNullOrWhiteSpace(request?.Name) ? $"Copy of {source.Name}" : request.Name.Trim(),
            Assignments = source.Assignments.Select(a => new Domain.Entities.Assignment
            {
                SectionId = a.SectionId, DayPatternId = a.DayPatternId, StartSlot = a.StartSlot, SessionSlot = a.SessionSlot, HallId = a.HallId,
                InstructorId = a.InstructorId, LockTime = a.LockTime, LockHall = a.LockHall, LockInstructor = a.LockInstructor,
            }).ToList(),
        };
        db.TimetableVersions.Add(copy);
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = copy.Id },
            new VersionDto(copy.Id, copy.TermId, copy.Name, copy.Status, copy.Origin, copy.CreatedAt, copy.Assignments.Count, null, null, null, source.Id));
    }

    public sealed record ViolationDto(string RuleId, string Message, IReadOnlyList<int> SectionIds, int? InstructorId, int? HallId, int Units);
    public sealed record SoftScoreDto(string RuleId, int Weight, int Units, long Penalty);
    public sealed record EvaluationDto(bool IsFeasible, int HardViolationCount, long SoftPenalty, IReadOnlyList<int> UnassignedSectionIds,
        List<ViolationDto> HardViolations, List<SoftScoreDto> SoftScores, List<ViolationDto> SoftViolations);

    /// <summary>
    /// The shared evaluator's verdict on a version (NFR-006, NFR-014, RPT-007): hard violations by rule ID, soft
    /// penalties by goal with the template's weights (D-26), and unassigned sections (FR-058).
    /// </summary>
    [Authorize(Policy = Policies.AdminOrDean)]
    [HttpGet("{id:guid}/evaluation")]
    public async Task<ActionResult<EvaluationDto>> GetEvaluation(Guid id, [FromQuery] int? templateId, CancellationToken ct)
    {
        var version = await db.TimetableVersions.AsNoTracking().VisibleTo(User).SingleOrDefaultAsync(v => v.Id == id, ct);
        if (version is null) return NotFound();
        var builder = new Infrastructure.Solving.ProblemInstanceBuilder(db);
        var instance = await builder.BuildForVersionAsync(version.TermId, templateId, id, ct);
        return ToEvaluationDto(Solver.Evaluation.Evaluator.Default().Evaluate(instance, await builder.LoadVersionAsync(id, ct)));
    }

    internal static ViolationDto ToViolationDto(Solver.Evaluation.Violation v) => new(v.RuleId, v.Message, v.SectionIds, v.InstructorId, v.HallId, v.Units);

    internal static EvaluationDto ToEvaluationDto(Solver.Evaluation.EvaluationResult r) =>
        new(r.IsFeasible, r.HardViolations.Count, r.SoftPenalty, r.UnassignedSectionIds,
            r.HardViolations.Select(ToViolationDto).ToList(),
            r.SoftScores.Select(s => new SoftScoreDto(s.RuleId, s.Weight, s.Units, s.Penalty)).ToList(),
            r.SoftViolations.Select(ToViolationDto).ToList());

    public sealed record AcceptanceDto(
        int A1HardViolations, IReadOnlyDictionary<string, int> A1HardByRule, bool A1Pass,
        int A2DoubleBookings, bool A2Pass,
        int A3SectionsWithPreference, int A3SectionsInPreferredSlot, double A3PreferredShare, bool A3Pass,
        int A4SaturdayBreaches, int A4InstructorsNoSaturday, bool A4Pass,
        int A5Unassigned, bool A5Pass,
        double? A6RunSeconds, bool? A6Pass,
        long SoftPenalty);

    /// <summary>
    /// Acceptance measures A1–A6 of spec §19.1 for a version (FR-039, RPT-011), counted only by
    /// <see cref="Solver.Evaluation.AcceptanceMeasures"/> on the shared evaluator's result. A6 is the wall time of the
    /// run that made the version (NFR-002); null for imported or manual versions. Pass marks use the §19.1 targets.
    /// </summary>
    [Authorize(Policy = Policies.AdminOrDean)]
    [HttpGet("{id:guid}/acceptance")]
    public async Task<ActionResult<AcceptanceDto>> GetAcceptance(Guid id, [FromQuery] int? templateId, CancellationToken ct)
    {
        var version = await db.TimetableVersions.AsNoTracking().VisibleTo(User).Where(v => v.Id == id)
            .Select(v => new { v.TermId, RunSeconds = v.Run == null ? null : v.Run.WallSeconds }).SingleOrDefaultAsync(ct);
        return version is null ? NotFound() : await MeasureAsync(db, id, version.TermId, version.RunSeconds, templateId, ct);
    }

    /// <summary>A1–A6 of a version. It checks no visibility: the caller does (D-51, D-60).</summary>
    internal static async Task<AcceptanceDto> MeasureAsync(TimetablingDbContext db, Guid id, int termId, double? runSeconds, int? templateId, CancellationToken ct)
    {
        var builder = new Infrastructure.Solving.ProblemInstanceBuilder(db);
        var instance = await builder.BuildForVersionAsync(termId, templateId, id, ct);
        var timetable = await builder.LoadVersionAsync(id, ct);
        return ToAcceptanceDto(instance, Solver.Evaluation.AcceptanceMeasures.From(instance, timetable, Solver.Evaluation.Evaluator.Default().Evaluate(instance, timetable)), runSeconds);
    }

    /// <summary>
    /// The measures with the pass marks of §19.1; also used by the assistant (FR-045). A4InstructorsNoSaturday is the
    /// number of the term's active instructors who answered 'No' to Saturday (SC-002): 0 tells the page A4 has nothing to count.
    /// </summary>
    internal static AcceptanceDto ToAcceptanceDto(Solver.Model.ProblemInstance instance, Solver.Evaluation.AcceptanceMeasures a, double? runSeconds) =>
        new(
            a.HardTotal, a.HardByRule, a.HardTotal == 0,
            a.DoubleBookings, a.DoubleBookings == 0,
            a.SectionsWithPreference, a.SectionsInPreferredSlot, a.PreferredShare, a.PreferredShare >= AcceptanceTargets.MinPreferredShare,
            a.SaturdayBreaches, Solver.Evaluation.AcceptanceMeasures.InstructorsAnsweredNoToSaturday(instance), a.SaturdayBreaches < AcceptanceTargets.SaturdayBreachesBelow,
            a.Unassigned, a.Unassigned < AcceptanceTargets.UnassignedBelow,
            runSeconds, runSeconds is { } s ? s <= AcceptanceTargets.MaxRunSeconds : null,
            a.SoftPenalty);

    /// <summary>
    /// Excel export of a version (FR-047, RPT-013, D-30, D-43): sheet Main (hall view, laid out like the university
    /// workbook), Sections (with locks), Instructors, Programs (clash groups) and Evaluation (shared evaluator,
    /// default template).
    /// </summary>
    [Authorize(Policy = Policies.AdminOrDean)]
    [HttpGet("{id:guid}/export.xlsx")]
    [ProducesResponseType<Stream>(StatusCodes.Status200OK, Infrastructure.Export.ExportedFile.ContentType)]   // binary in OpenAPI
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> Export(Guid id, CancellationToken ct)
    {
        if (!await db.TimetableVersions.VisibleTo(User).AnyAsync(v => v.Id == id, ct)) return NotFound();
        var file = await new Infrastructure.Export.TimetableExporter(db).ExportAsync(id, DateTimeOffset.UtcNow, ct);
        return file is null ? NotFound() : File(file.Content, Infrastructure.Export.ExportedFile.ContentType, file.FileName);
    }

    /// <summary>
    /// PDF export of a version (FR-047, RPT-013, D-83), with the rights of the Excel export: hall view (one page per day
    /// pattern), instructor view and program view.
    /// </summary>
    [Authorize(Policy = Policies.AdminOrDean)]
    [HttpGet("{id:guid}/export.pdf")]
    [ProducesResponseType<Stream>(StatusCodes.Status200OK, Infrastructure.Export.ExportedFile.PdfContentType)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> ExportPdf(Guid id, CancellationToken ct)
    {
        if (!await db.TimetableVersions.VisibleTo(User).AnyAsync(v => v.Id == id, ct)) return NotFound();
        var file = await new Infrastructure.Export.TimetableExporter(db).ExportPdfAsync(id, DateTimeOffset.UtcNow, ct);
        return file is null ? NotFound() : File(file.Content, Infrastructure.Export.ExportedFile.PdfContentType, file.FileName);
    }

    /// <summary>Length is the course group's meeting length in slots: 2 = 3-hour block (D-39, HC-013).</summary>
    [HttpGet("{id:guid}/assignments")]
    public async Task<ActionResult<List<AssignmentDto>>> GetAssignments(Guid id, CancellationToken ct)
    {
        if (!await db.TimetableVersions.VisibleTo(User).AnyAsync(v => v.Id == id, ct)) return NotFound();
        var show = ShowsHowMade;   // locks only for Admin and Dean (D-77)
        return await db.Assignments.AsNoTracking().Where(a => a.VersionId == id)
            .Join(db.Offerings, a => a.Section!.OfferingId, o => o.Id, (a, o) => new { a, o })
            .OrderBy(x => x.o.CourseGroup!.Label).ThenBy(x => x.a.Section!.Number)
            .Select(x => new AssignmentDto(x.a.Id, x.a.SectionId, x.o.CourseGroupId, x.o.CourseGroup!.Label, x.a.Section!.Number,
                x.a.DayPatternId, x.a.StartSlot, x.o.CourseGroup.MeetingSlots, x.a.HallId, x.a.InstructorId,
                show && x.a.LockTime, show && x.a.LockHall, show && x.a.LockInstructor, x.a.SessionSlot, x.o.CourseGroup.IsPlaceholder))
            .ToListAsync(ct);
    }
}

/// <summary>
/// Targets of spec §19.1 (RPT-011): A3 at least the manual draft's 93 %, A4 below its 7, A5 below its 31, A6 within
/// 10 minutes (NFR-002). A1 and A2 must be 0.
/// </summary>
public static class AcceptanceTargets
{
    public const double MinPreferredShare = 0.93;
    public const int SaturdayBreachesBelow = 7;
    public const int UnassignedBelow = 31;
    public const double MaxRunSeconds = 600;
}
