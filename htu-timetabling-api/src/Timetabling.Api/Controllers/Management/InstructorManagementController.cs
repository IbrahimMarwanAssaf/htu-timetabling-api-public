using Timetabling.Infrastructure.Import;
using Microsoft.AspNetCore.Authorization;
using Timetabling.Api.Auth;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Api.Controllers.Management;

/// <summary>
/// Instructor management (FE-05; FR-051, FR-055, D-21…D-23, D-45, D-48): add, edit and deactivate instructors, their
/// aliases, per-person limit overrides, and eligible courses per term. The administrator may remove any eligible course,
/// whatever its source, and allow others (D-23, D-55). The list is <c>GET /api/instructors</c>.
/// </summary>
[Authorize(Policy = Policies.AdminOrDean)]
[ApiController]
[Route("api/instructors")]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ManagementResults.ProblemJson)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, ManagementResults.ProblemJson)]
public class InstructorManagementController(TimetablingDbContext db) : ControllerBase
{
    /// <summary>
    /// Minimum load of D-22 (SC-022) in Fall/Spring; Summer uses 1. The administrator may only lower it per person
    /// (D-22, D-28, FR-055), so an override above this value is refused.
    /// </summary>
    public const int DefaultMinSections = 2;

    /// <summary>
    /// A new instructor. Rank: one of the 7 ranks of §12.4 (D-21, D-45). Without <c>AvailableInSummer</c> the
    /// instructor starts as not available, and the next import sets the value from the Summer 2026 timetable (D-56).
    /// </summary>
    public sealed record InstructorCreateRequest(
        [Required, StringLength(200)] string Name,
        [Required] Rank? Rank,
        bool? AvailableInSummer = null);

    /// <summary>Edit name, rank (D-45: all 7 ranks), Summer availability (D-22) and active flag (FR-051).</summary>
    public sealed record InstructorUpdateRequest(
        [Required, StringLength(200)] string Name,
        [Required] Rank? Rank,
        [Required] bool? AvailableInSummer,
        [Required] bool? IsActive);

    /// <summary>Per-person overrides (FR-055, D-21, D-22); null = the rank default (§12.4) or the term minimum (D-22).</summary>
    public sealed record InstructorOverridesRequest(
        [Range(0, int.MaxValue)] int? MaxSections,
        [Range(0, int.MaxValue)] int? MaxSubjects,
        [Range(0, int.MaxValue)] int? MinSections);

    public sealed record AliasRequest([Required, StringLength(200)] string Alias);

    /// <summary>An administrator-allowed course for one term (D-23, D-48, FR-055).</summary>
    public sealed record AllowedCourseRequest([Required] int? TermId, [Required] int? CourseGroupId);

    /// <summary>
    /// One instructor. <c>RankMaxSections</c>/<c>RankMaxSubjects</c> are the §12.4 limits of the rank;
    /// <c>MaxSections</c>/<c>MaxSubjects</c> the effective ones after overrides. <c>SummerAvailabilitySource</c> (D-56):
    /// <c>Summer2026Workbook</c>, <c>SetByAdmin</c>, or null while no import has set the value.
    /// </summary>
    public sealed record InstructorDetailDto(
        int Id, string Name, Rank Rank, bool IsActive, bool AvailableInSummer,
        int RankMaxSections, int RankMaxSubjects, int MaxSections, int MaxSubjects,
        int? MaxSectionsOverride, int? MaxSubjectsOverride, int? MinSectionsOverride, string[] Aliases,
        SummerAvailabilitySource? SummerAvailabilitySource);

    /// <summary>
    /// One eligible course and its source. <c>CarriedFromTermId</c>/<c>CarriedFromTerm</c>: the earlier term a ticked or
    /// admin-allowed course was carried over from (D-55), else null. <c>Editable</c> is true: any entry can be removed.
    /// </summary>
    public sealed record EligibilityEntryDto(int CourseGroupId, string Label, EligibilitySource Source, bool Editable,
        int? CarriedFromTermId, string? CarriedFromTerm);

    /// <summary>
    /// Why a course was left out: the administrator removed it, in this term or, before this term was created, in another
    /// one (<c>RemovedInTerm</c>, <c>RemovedBy</c>, <c>RemovedAt</c>; D-61). <c>TickedInForm</c>: the instructor's form for this term ticks it; it was not added,
    /// and the administrator may allow it with <c>POST …/eligibility</c> (D-55).
    /// </summary>
    public sealed record RemovedCourseDto(int CourseGroupId, string Label, string? RemovedBy, DateTimeOffset RemovedAt,
        int RemovedInTermId, string RemovedInTerm, bool TickedInForm);

    /// <summary>Answered for this term; carried over from an earlier term and not answered yet; or no answers at all (D-29, D-55).</summary>
    public enum FormAnswerStatus { Answered = 1, CarriedOver = 2, Missing = 3 }

    public sealed record FormCourseDto(int CourseGroupId, string Label);

    /// <summary>
    /// An active instructor's form answers for a term. <c>PreferredSlots</c>, <c>OkWithSaturday</c> and <c>Priority</c>
    /// are null when Missing. <c>RemovedButTicked</c>: ticked courses not added because the administrator removed them.
    /// </summary>
    public sealed record FormAnswerDto(int InstructorId, string Name, FormAnswerStatus Status, int? CarriedFromTermId, string? CarriedFromTerm,
        int[]? PreferredSlots, bool? OkWithSaturday, PreferencePriority? Priority, List<FormCourseDto> RemovedButTicked);

    [Authorize(Policy = Policies.Admin)]
    [HttpPost]
    [ProducesResponseType<InstructorDetailDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<InstructorDetailDto>> Create(InstructorCreateRequest request, CancellationToken ct)
    {
        var name = request.Name.Trim();
        if (!ValidRank(request.Rank)) return ValidationProblem(ModelState);
        if (await NameClashAsync(name, null, ct) is { } clash) return this.ConflictProblem(clash);

        var instructor = new Instructor
        {
            Name = name, Rank = request.Rank!.Value, AvailableInSummer = request.AvailableInSummer ?? false,
            SummerAvailabilitySource = request.AvailableInSummer is null ? null : SummerAvailabilitySource.SetByAdmin,   // D-56
        };
        db.Instructors.Add(instructor);
        if (await SaveAsync(ct) is { } conflict) return conflict;
        return CreatedAtAction(nameof(Get), new { id = instructor.Id }, await LoadAsync(instructor.Id, ct));
    }

    /// <summary>One instructor with limits and aliases.</summary>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [HttpGet("{id:int}")]
    public async Task<ActionResult<InstructorDetailDto>> Get(int id, CancellationToken ct) =>
        await LoadAsync(id, ct) is { } dto ? dto : NotFound();

    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.Admin)]
    [HttpPut("{id:int}")]
    public async Task<ActionResult<InstructorDetailDto>> Update(int id, InstructorUpdateRequest request, CancellationToken ct)
    {
        var instructor = await db.Instructors.FindAsync([id], ct);
        if (instructor is null) return NotFound();
        if (!ValidRank(request.Rank)) return ValidationProblem(ModelState);
        var name = request.Name.Trim();
        if (await NameClashAsync(name, id, ct) is { } clash) return this.ConflictProblem(clash);

        instructor.Name = name;
        instructor.Rank = request.Rank!.Value;                    // D-21, D-45
        if (instructor.AvailableInSummer != request.AvailableInSummer!.Value)
        {
            instructor.AvailableInSummer = request.AvailableInSummer.Value;
            instructor.SummerAvailabilitySource = SummerAvailabilitySource.SetByAdmin;   // D-56: re-import keeps it
        }
        instructor.IsActive = request.IsActive!.Value;
        if (await OverrideProblemAsync(instructor, ct) is { } problem) return problem;   // a lower rank limit may now be below the minimum
        if (await SaveAsync(ct) is { } conflict) return conflict;
        return await LoadAsync(id, ct) is { } dto ? dto : NotFound();
    }

    /// <summary>
    /// Removes the instructor from planning (FR-051): inactive instructors are left out of new runs and evaluations,
    /// while past versions keep their assignments. Re-activate with <c>PUT</c> and <c>isActive: true</c>.
    /// </summary>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.Admin)]
    [HttpPost("{id:int}/deactivate")]
    public async Task<ActionResult<InstructorDetailDto>> Deactivate(int id, CancellationToken ct)
    {
        var instructor = await db.Instructors.FindAsync([id], ct);
        if (instructor is null) return NotFound();
        instructor.IsActive = false;
        await db.SaveChangesAsync(ct);
        return await LoadAsync(id, ct) is { } dto ? dto : NotFound();
    }

    /// <summary>Sets all three overrides at once (FR-055); send null to return to the default.</summary>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.Admin)]
    [HttpPut("{id:int}/overrides")]
    public async Task<ActionResult<InstructorDetailDto>> SetOverrides(int id, InstructorOverridesRequest request, CancellationToken ct)
    {
        var instructor = await db.Instructors.FindAsync([id], ct);
        if (instructor is null) return NotFound();
        instructor.MaxSectionsOverride = request.MaxSections;     // HC-010, D-21: any limit may be overridden per person
        instructor.MaxSubjectsOverride = request.MaxSubjects;
        instructor.MinSectionsOverride = request.MinSections;     // SC-022, D-22: lowering only
        if (await OverrideProblemAsync(instructor, ct) is { } problem) return problem;
        await db.SaveChangesAsync(ct);
        return await LoadAsync(id, ct) is { } dto ? dto : NotFound();
    }

    /// <summary>
    /// Adds a name variant used in the workbooks or the form (FR-051, DATA-020). An alias belongs to one instructor
    /// and may not be another instructor's name.
    /// </summary>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.Admin)]
    [HttpPost("{id:int}/aliases")]
    public async Task<ActionResult<InstructorDetailDto>> AddAlias(int id, AliasRequest request, CancellationToken ct)
    {
        if (!await db.Instructors.AnyAsync(i => i.Id == id, ct)) return NotFound();
        var alias = request.Alias.Trim();
        var lower = alias.ToLower();
        if (await db.InstructorAliases.AnyAsync(a => a.Alias.ToLower() == lower, ct))
            return this.ConflictProblem($"The alias '{alias}' is already used.");
        if (await db.Instructors.AnyAsync(i => i.Id != id && i.Name.ToLower() == lower, ct))
            return this.ConflictProblem($"'{alias}' is another instructor's name.");
        db.InstructorAliases.Add(new InstructorAlias { InstructorId = id, Alias = alias });
        if (await SaveAsync(ct) is { } conflict) return conflict;
        return await LoadAsync(id, ct) is { } dto ? dto : NotFound();
    }

    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.Admin)]
    [HttpDelete("{id:int}/aliases/{alias}")]
    public async Task<ActionResult<InstructorDetailDto>> RemoveAlias(int id, string alias, CancellationToken ct)
    {
        alias = this.AliasFromUrl(alias);
        var entry = await db.InstructorAliases.SingleOrDefaultAsync(a => a.InstructorId == id && a.Alias == alias, ct);
        if (entry is null) return NotFound();
        db.InstructorAliases.Remove(entry);
        await db.SaveChangesAsync(ct);
        return await LoadAsync(id, ct) is { } dto ? dto : NotFound();
    }

    /// <summary>
    /// The instructor's eligible courses in a term by source (D-23): ticked, taught before, allowed by the
    /// administrator, with the term each was carried over from (D-55).
    /// </summary>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [HttpGet("{id:int}/eligibility")]
    public async Task<ActionResult<List<EligibilityEntryDto>>> GetEligibility(int id, [FromQuery, Required] int? termId, CancellationToken ct)
    {
        if (!await db.Instructors.AnyAsync(i => i.Id == id, ct) || !await db.Terms.AnyAsync(t => t.Id == termId, ct)) return NotFound();
        return await EligibilityAsync(id, termId!.Value, ct);
    }

    /// <summary>Allows a course the instructor did not tick or teach before, or adds a removed
    /// course back, for one term (D-23, D-48, FR-055; HC-009). Other existing terms don't change (D-61).</summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpPost("{id:int}/eligibility")]
    [ProducesResponseType<List<EligibilityEntryDto>>(StatusCodes.Status201Created)]
    public async Task<ActionResult<List<EligibilityEntryDto>>> AllowCourse(int id, AllowedCourseRequest request, CancellationToken ct)
    {
        if (!await db.Instructors.AnyAsync(i => i.Id == id, ct)) return NotFound();
        if (!await db.Terms.AnyAsync(t => t.Id == request.TermId, ct))
            ModelState.AddModelError(nameof(request.TermId), $"Term {request.TermId} does not exist.");
        if (!await db.CourseGroups.AnyAsync(g => g.Id == request.CourseGroupId, ct))
            ModelState.AddModelError(nameof(request.CourseGroupId), $"Course group {request.CourseGroupId} does not exist.");
        if (await db.CourseGroups.AnyAsync(g => g.Id == request.CourseGroupId && g.IsPlaceholder, ct))
            ModelState.AddModelError(nameof(request.CourseGroupId), "This course is taught by another school, so it has no SCI instructor (HC-029).");
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        var existing = await db.Eligibilities.AsNoTracking()
            .Where(e => e.InstructorId == id && e.CourseGroupId == request.CourseGroupId && (e.TermId == request.TermId || e.TermId == null))
            .Select(e => e.Source).ToListAsync(ct);
        if (existing.Count > 0)
            return this.ConflictProblem($"The instructor is already eligible for this course in this term ({string.Join(", ", existing.Distinct())}).");

        db.Eligibilities.Add(new Eligibility
        {
            InstructorId = id, CourseGroupId = request.CourseGroupId!.Value, TermId = request.TermId, Source = EligibilitySource.AllowedByAdmin,
        });
        await RemovalRecords.AddedAsync(db, RemovedItemKind.EligibleCourse, request.CourseGroupId!.Value,
            instructorId: id, termId: request.TermId, by: User.Identity?.Name, ct: ct);   // D-52, D-61
        if (await SaveAsync(ct) is { } conflict) return conflict;
        var list = await EligibilityAsync(id, request.TermId!.Value, ct);
        return CreatedAtAction(nameof(GetEligibility), new { id, termId = request.TermId }, list);
    }

    /// <summary>
    /// Removes a course from the instructor's eligible courses in a term, whatever its sources (D-55, HC-009). The
    /// removal is recorded, so a re-import or a rebuild does not bring it back (D-52), and a term created later starts
    /// without the course unless it is added again in any term (D-61).
    /// </summary>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.Admin)]
    [HttpDelete("{id:int}/eligibility")]
    public async Task<ActionResult<List<EligibilityEntryDto>>> RemoveEligibleCourse(
        int id, [FromQuery, Required] int? termId, [FromQuery, Required] int? courseGroupId, CancellationToken ct)
    {
        var entries = await db.Eligibilities
            .Where(e => e.InstructorId == id && e.CourseGroupId == courseGroupId && (e.TermId == termId || e.TermId == null))
            .ToListAsync(ct);
        if (entries.Count == 0) return NotFound();
        db.Eligibilities.RemoveRange(entries);
        await RemovalRecords.RemovedAsync(db, RemovedItemKind.EligibleCourse, courseGroupId!.Value,
            instructorId: id, termId: termId, by: User.Identity?.Name, ct: ct);
        await db.SaveChangesAsync(ct);
        return await EligibilityAsync(id, termId!.Value, ct);
    }

    /// <summary>Courses the administrator removed from the instructor in a term, and whether the new form ticks them (D-52, D-55).</summary>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [HttpGet("{id:int}/removed-courses")]
    public async Task<ActionResult<List<RemovedCourseDto>>> GetRemovedCourses(int id, [FromQuery, Required] int? termId, CancellationToken ct)
    {
        if (!await db.Instructors.AnyAsync(i => i.Id == id, ct) || !await db.Terms.AnyAsync(t => t.Id == termId, ct)) return NotFound();
        return await (from r in db.RemovedImportItems.AsNoTracking()
                      where r.Kind == RemovedItemKind.EligibleCourse && r.InstructorId == id && r.TermId == termId
                      join g in db.CourseGroups on r.CourseGroupId equals g.Id
                      join t in db.Terms on (r.CarriedFromTermId ?? r.TermId) equals t.Id
                      orderby g.Label
                      select new RemovedCourseDto(g.Id, g.Label, r.RemovedBy, r.RemovedAt, t.Id, t.Name, r.TickedInForm)).ToListAsync(ct);
    }

    /// <summary>Who has answered the form for a term, whose answers are carried over, and who has none (D-29, D-55, FR-048).</summary>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [HttpGet("form-answers")]
    public async Task<ActionResult<List<FormAnswerDto>>> GetFormAnswers([FromQuery, Required] int? termId, CancellationToken ct)
    {
        var terms = await db.Terms.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        if (!terms.ContainsKey(termId!.Value)) return NotFound();
        var answers = await db.InstructorPreferences.AsNoTracking().Where(p => p.TermId == termId).ToDictionaryAsync(p => p.InstructorId, ct);
        var refused = (await (from r in db.RemovedImportItems
                              where r.Kind == RemovedItemKind.EligibleCourse && r.TermId == termId && r.TickedInForm
                              join g in db.CourseGroups on r.CourseGroupId equals g.Id
                              orderby g.Label
                              select new { r.InstructorId, g.Id, g.Label }).ToListAsync(ct))
            .ToLookup(x => x.InstructorId, x => new FormCourseDto(x.Id, x.Label));
        var instructors = await db.Instructors.AsNoTracking().Where(i => i.IsActive).OrderBy(i => i.Name).Select(i => new { i.Id, i.Name }).ToListAsync(ct);
        return instructors.Select(i =>
        {
            var p = answers.GetValueOrDefault(i.Id);
            var status = p is null ? FormAnswerStatus.Missing : p.CarriedFromTermId is null ? FormAnswerStatus.Answered : FormAnswerStatus.CarriedOver;
            return new FormAnswerDto(i.Id, i.Name, status, p?.CarriedFromTermId, p?.CarriedFromTermId is { } from ? terms[from] : null,
                p?.PreferredSlots.ToArray(), p?.OkWithSaturday, p?.Priority, refused[i.Id].ToList());
        }).ToList();
    }

    private bool ValidRank(Rank? rank)
    {
        if (rank is { } r && Enum.IsDefined(r)) return true;
        ModelState.AddModelError(nameof(Rank), "Rank must be one of the 7 ranks of spec §12.4.");
        return false;
    }

    /// <summary>The override rules of FR-055 that the spec states (D-21, D-22).</summary>
    private async Task<ObjectResult?> OverrideProblemAsync(Instructor i, CancellationToken ct)
    {
        if (i.MinSectionsOverride is { } min)
        {
            if (min > DefaultMinSections)
                return this.RuleViolation("SC-022", "MinSections",
                    $"The minimum load can only be lowered per person (D-22, D-28): at most {DefaultMinSections} sections. It applies to Fall and Spring; Summer keeps 1 (D-52).");
            var max = i.MaxSectionsOverride ?? (await db.RankLimits.AsNoTracking().SingleAsync(r => r.Rank == i.Rank, ct)).MaxSections;
            if (min > max)
                return this.RuleViolation("HC-010", "MinSections",
                    $"The minimum load ({min}) is above the maximum sections ({max}) for this instructor (D-21).");
        }
        return null;
    }

    /// <summary>Names must stay unique, also against aliases, because imports map names and aliases to one instructor (DATA-020).</summary>
    private async Task<string?> NameClashAsync(string name, int? self, CancellationToken ct)
    {
        var lower = name.ToLower();
        if (await db.Instructors.AnyAsync(i => i.Id != self && i.Name.ToLower() == lower, ct))
            return $"An instructor named '{name}' already exists.";
        if (await db.InstructorAliases.AnyAsync(a => a.InstructorId != self && a.Alias.ToLower() == lower, ct))
            return $"'{name}' is an alias of another instructor.";
        return null;
    }

    private async Task<ObjectResult?> SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateException e) when (e.IsUniqueViolation())
        {
            return this.ConflictProblem("The value is already used by another record.");
        }
    }

    private async Task<InstructorDetailDto?> LoadAsync(int id, CancellationToken ct)
    {
        var i = await db.Instructors.AsNoTracking().Include(x => x.Aliases).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (i is null) return null;
        var limit = await db.RankLimits.AsNoTracking().SingleAsync(r => r.Rank == i.Rank, ct);   // §12.4, D-21
        return new InstructorDetailDto(i.Id, i.Name, i.Rank, i.IsActive, i.AvailableInSummer,
            limit.MaxSections, limit.MaxSubjects, i.MaxSectionsOverride ?? limit.MaxSections, i.MaxSubjectsOverride ?? limit.MaxSubjects,
            i.MaxSectionsOverride, i.MaxSubjectsOverride, i.MinSectionsOverride,
            i.Aliases.Select(a => a.Alias).Order().ToArray(), i.SummerAvailabilitySource);
    }

    private async Task<List<EligibilityEntryDto>> EligibilityAsync(int id, int termId, CancellationToken ct) =>
        await db.Eligibilities.AsNoTracking()
            .Where(e => e.InstructorId == id && (e.TermId == termId || e.TermId == null))
            .Join(db.CourseGroups, e => e.CourseGroupId, g => g.Id, (e, g) => new { e, g.Label })
            .OrderBy(x => x.Label).ThenBy(x => x.e.Source)
            .Select(x => new EligibilityEntryDto(x.e.CourseGroupId, x.Label, x.e.Source, true, x.e.CarriedFromTermId,
                db.Terms.Where(t => t.Id == x.e.CarriedFromTermId).Select(t => t.Name).FirstOrDefault()))
            .ToListAsync(ct);
}
