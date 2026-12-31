using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Numerics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Timetabling.Api.Auth;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import;
using static Timetabling.Api.Controllers.TimeGridController;

namespace Timetabling.Api.Controllers.Management;

/// <summary>
/// Settings that used to be fixed data (D-83): rank and section limits (FR-018), time slots and day patterns (FR-015),
/// study plans (FR-016) and program names (FR-010). A change that affects stored versions answers 409 with
/// <c>affectedVersions</c> until <c>confirm</c> is true. Time slots and patterns are read from <c>GET /api/time-grid</c>.
/// </summary>
[Authorize(Policy = Policies.AdminOrDean)]
[ApiController]
[Route("api/settings")]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ManagementResults.ProblemJson)]
public class SettingsController(TimetablingDbContext db) : ControllerBase
{
    /// <summary>Only a guard against typing errors; the real limits are the administrator's (D-20, D-21).</summary>
    private const int Highest = 1000;

    // ---------- Limits (FR-018, D-20, D-21, HC-010, HC-011) ----------

    public sealed record RankLimitDto([Required] Rank? Rank, [Required, Range(1, Highest)] int? MaxSections, [Required, Range(1, Highest)] int? MaxSubjects);
    public sealed record SectionLimitsDto([Required, Range(1, Highest)] int? Pearson, [Required, Range(1, Highest)] int? Other);
    public sealed record LimitsDto(List<RankLimitDto> Ranks, SectionLimitsDto SectionLimits);
    /// <summary>All 7 ranks and both section limits, replaced as a whole.</summary>
    public sealed record LimitsUpdateRequest([Required] List<RankLimitDto> Ranks, [Required] SectionLimitsDto SectionLimits, bool Confirm = false);

    [HttpGet("limits")]
    public async Task<LimitsDto> GetLimits(CancellationToken ct)
    {
        var limits = await db.SectionLimits.AsNoTracking().SingleAsync(ct);
        return new LimitsDto(
            await db.RankLimits.AsNoTracking().OrderBy(r => r.Rank).Select(r => new RankLimitDto(r.Rank, r.MaxSections, r.MaxSubjects)).ToListAsync(ct),
            new SectionLimitsDto(limits.Pearson, limits.Other));
    }

    /// <summary>
    /// Changes the limits. A per-person override (FR-055) and an approved +1/+2 (D-20) stay as they are. The section limits
    /// are written to every course's <c>sectionLimit</c>.
    /// </summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpPut("limits")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, ManagementResults.ProblemJson)]
    public async Task<ActionResult<LimitsDto>> UpdateLimits(LimitsUpdateRequest request, CancellationToken ct)
    {
        var allRanks = Enum.GetValues<Rank>();
        if (request.Ranks.Count != allRanks.Length || !request.Ranks.Select(r => r.Rank!.Value).ToHashSet().SetEquals(allRanks))
        {
            ModelState.AddModelError(nameof(request.Ranks), "Send each of the 7 ranks exactly once.");
            return ValidationProblem(ModelState);
        }
        await using var tx = await db.BeginSettingsChangeAsync(ct);
        var stored = await db.RankLimits.ToDictionaryAsync(r => r.Rank, ct);
        var wanted = request.Ranks.ToDictionary(r => r.Rank!.Value, r => (Sections: r.MaxSections!.Value, Subjects: r.MaxSubjects!.Value));
        var (pearson, other) = (request.SectionLimits.Pearson!.Value, request.SectionLimits.Other!.Value);

        // HC-010: the same check as on the Instructors screen: a personal minimum may not be above the maximum.
        var lowered = allRanks.Where(r => wanted[r].Sections < stored[r].MaxSections).ToList();
        var minimums = await db.Instructors.AsNoTracking()
            .Where(i => lowered.Contains(i.Rank) && i.MinSectionsOverride != null && i.MaxSectionsOverride == null).OrderBy(i => i.Name)
            .Select(i => new { i.Name, i.Rank, Min = i.MinSectionsOverride!.Value }).ToListAsync(ct);
        if (minimums.Where(i => i.Min > wanted[i.Rank].Sections).Select(i => i.Name).ToList() is { Count: > 0 } people)
            return this.RuleViolation("HC-010", nameof(request.Ranks),
                $"The own minimum load of {string.Join(", ", people)} would be above the new maximum sections (D-21). Change it first.");

        // HC-011, D-20: a lower limit may not leave a planned section above limit + approved seats, as on the course screen.
        var tooLarge = await (from s in db.Sections
                              join o in db.Offerings on s.OfferingId equals o.Id
                              join t in db.Terms on o.TermId equals t.Id
                              let limit = o.CourseGroup!.Pearson == PearsonLevel.None ? other : pearson
                              where !o.CourseGroup!.IsPlaceholder && limit < o.CourseGroup.SectionLimit && s.PlanningSize > limit + s.CapacityOverride
                              orderby t.Name, o.CourseGroup!.Label, s.Number
                              select new { Term = t.Name, o.CourseGroup!.Label, s.Number, s.PlanningSize }).ToListAsync(ct);
        if (tooLarge.Count > 0)
            return this.RuleViolation("HC-011", nameof(request.SectionLimits),
                $"These sections would be too large: {string.Join(", ", tooLarge.Take(10).Select(s => $"{s.Label} {s.Number} ({s.Term}, {s.PlanningSize} students)"))}"
                + $"{(tooLarge.Count > 10 ? $" and {tooLarge.Count - 10} more" : "")}. Lower their planning size first.");

        // A personal override hides the rank's value, so only the other instructors are affected (FR-055). The section
        // limit counts for every section of the term, scheduled or not (HC-011, D-11); not for placeholders (HC-029).
        var bySections = allRanks.Where(r => wanted[r].Sections != stored[r].MaxSections).ToList();
        var bySubjects = allRanks.Where(r => wanted[r].Subjects != stored[r].MaxSubjects).ToList();
        var affected = db.TimetableVersions.Where(v =>
            v.Assignments.Any(a => db.Instructors.Any(i => i.Id == a.InstructorId
                && ((bySections.Contains(i.Rank) && i.MaxSectionsOverride == null) || (bySubjects.Contains(i.Rank) && i.MaxSubjectsOverride == null))))
            || db.Offerings.Any(o => o.TermId == v.TermId && !o.CourseGroup!.IsPlaceholder
                && o.CourseGroup.SectionLimit != (o.CourseGroup.Pearson == PearsonLevel.None ? other : pearson)));
        if (await this.NeedsConfirmationAsync(affected, request.Confirm, ct) is { } conflict) return conflict;

        foreach (var r in allRanks) (stored[r].MaxSections, stored[r].MaxSubjects) = wanted[r];
        var section = await db.SectionLimits.SingleAsync(ct);
        (section.Pearson, section.Other) = (pearson, other);
        await db.SaveChangesAsync(ct);
        await db.CourseGroups.Where(g => g.SectionLimit != (g.Pearson == PearsonLevel.None ? other : pearson))
            .ExecuteUpdateAsync(u => u.SetProperty(g => g.SectionLimit, g => g.Pearson == PearsonLevel.None ? other : pearson), ct);
        await tx.CommitAsync(ct);
        return await GetLimits(ct);
    }

    // ---------- Time slots (FR-015, D-03) ----------

    /// <summary><c>Start</c> and <c>End</c> as "HH:mm".</summary>
    public sealed record SlotUpdate([Required] int? Index, [Required] string Start, [Required] string End, [Required] bool? IsOverflow);
    public sealed record SlotsUpdateRequest([Required] List<SlotUpdate> Slots, bool Confirm = false);
    public sealed record SlotsDto(List<SlotDto> Slots);

    /// <summary>
    /// The times of the six slots and which one is the overflow slot (SC-014). The number stays six (D-83), so sections,
    /// form answers and unavailable times keep their slot number and move with its time.
    /// </summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpPut("time-slots")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
    public async Task<ActionResult<SlotsDto>> UpdateSlots(SlotsUpdateRequest request, CancellationToken ct)
    {
        await using var tx = await db.BeginSettingsChangeAsync(ct);
        var stored = await db.TimeSlots.OrderBy(s => s.Index).ToListAsync(ct);
        void Bad(string message) => ModelState.AddModelError(nameof(request.Slots), message);

        var wanted = new List<(int Index, TimeOnly Start, TimeOnly End, bool Overflow)>();
        foreach (var s in request.Slots.OrderBy(s => s.Index))
        {
            if (!Clock(s.Start, out var start) || !Clock(s.End, out var end)) Bad($"Slot {s.Index}: write the times as HH:mm, for example 08:30.");
            else if (end <= start) Bad($"Slot {s.Index} must end after it starts.");
            else wanted.Add((s.Index!.Value, start, end, s.IsOverflow!.Value));
        }
        if (!request.Slots.Select(s => s.Index!.Value).Order().SequenceEqual(stored.Select(s => s.Index)))
            Bad($"Send each of the slots 1 to {stored.Count} exactly once; their number is fixed (D-83).");
        if (request.Slots.Count(s => s.IsOverflow == true) != 1) Bad("Exactly one slot is the overflow slot (FR-015, SC-014).");
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        foreach (var (a, b) in wanted.Zip(wanted.Skip(1)))
            if (b.Start < a.End) Bad($"Slot {b.Index} must not start before slot {a.Index} ends.");
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        var changed = stored.Zip(wanted)
            .Where(x => (x.First.Start, x.First.End, x.First.IsOverflow) != (x.Second.Start, x.Second.End, x.Second.Overflow)).Select(x => x.First.Index).ToList();
        var affected = db.TimetableVersions.Where(v => v.Assignments.Any(a => changed.Contains(a.StartSlot)
            || (a.SessionSlot != null && changed.Contains(a.SessionSlot.Value))
            || (changed.Contains(a.StartSlot + 1) && db.Offerings.Any(o => o.Id == a.Section!.OfferingId && o.CourseGroup!.MeetingSlots == 2))));   // HC-013
        if (await this.NeedsConfirmationAsync(affected, request.Confirm, ct) is { } conflict) return conflict;

        foreach (var (slot, w) in stored.Zip(wanted)) (slot.Start, slot.End, slot.IsOverflow) = (w.Start, w.End, w.Overflow);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new SlotsDto(stored.Select(s => new SlotDto(s.Index, Clock(s.Start), Clock(s.End), s.IsOverflow)).ToList());
    }

    private static bool Clock(string text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    private static string Clock(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    // ---------- Day patterns (FR-015, D-04, HC-012) ----------

    /// <summary><c>Days</c> as in <c>GET /api/time-grid</c>, for example "Sun, Wed".</summary>
    public sealed record DayPatternRequest(
        [Required, StringLength(50)] string Code, [Required] TeachingDays? Days, [Required] bool? ForFallSpring, [Required] bool? ForSummer);

    /// <summary>A new pattern is available to the next run and to manual moves; no stored version changes.</summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpPost("day-patterns")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, ManagementResults.ProblemJson)]
    public async Task<ActionResult<DayPatternDto>> AddPattern(DayPatternRequest request, CancellationToken ct)
    {
        await using var tx = await db.BeginSettingsChangeAsync(ct);
        if (await PatternProblemAsync(null, request, ct) is { } problem) return problem;
        var pattern = new DayPattern();
        Fill(pattern, request);
        db.DayPatterns.Add(pattern);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Created((string?)null, ToDto(pattern));
    }

    [Authorize(Policy = Policies.Admin)]
    [HttpPut("day-patterns/{id:int}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, ManagementResults.ProblemJson)]
    public async Task<ActionResult<DayPatternDto>> UpdatePattern(int id, DayPatternRequest request, CancellationToken ct)
    {
        await using var tx = await db.BeginSettingsChangeAsync(ct);
        if (await LockPatternAsync(id, ct) is not { } pattern) return NotFound();
        if (await WhyInUseAsync(pattern, ct) is { } reason) return this.ConflictProblem(reason);
        if (await PatternProblemAsync(id, request, ct) is { } problem) return problem;
        Fill(pattern, request);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToDto(pattern);
    }

    [Authorize(Policy = Policies.Admin)]
    [HttpDelete("day-patterns/{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
    public async Task<IActionResult> DeletePattern(int id, CancellationToken ct)
    {
        await using var tx = await db.BeginSettingsChangeAsync(ct);
        if (await LockPatternAsync(id, ct) is not { } pattern) return NotFound();
        if (await WhyInUseAsync(pattern, ct) is { } reason) return this.ConflictProblem(reason);
        db.DayPatterns.Remove(pattern);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }

    /// <summary>The pattern with a row lock: a move that puts a section on it at this moment is waited for, and then seen.</summary>
    private async Task<DayPattern?> LockPatternAsync(int id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM day_patterns WHERE id = {id} FOR UPDATE", ct);
        return await db.DayPatterns.SingleOrDefaultAsync(p => p.Id == id, ct);
    }

    private async Task<string?> WhyInUseAsync(DayPattern p, CancellationToken ct)
    {
        if (p.SessionDay != TeachingDays.None) return $"{p.Code} is a Bootcamp pattern; the two Bootcamp patterns are fixed (HC-027, D-06).";
        var versions = await db.TimetableVersions.CountAsync(v => v.Assignments.Any(a => a.DayPatternId == p.Id), ct);
        if (versions > 0)
            return $"{p.Code} is used by {versions} timetable version{(versions == 1 ? "" : "s")}, so it can't be changed or deleted. Add a new pattern instead.";
        if (await db.PlaceholderEvents.AnyAsync(e => e.DayPatternId == p.Id, ct))
            return $"{p.Code} is the agreed time of a course of another school, so it can't be changed or deleted.";
        // A run works on a copy of the data; its timetable may be about to use this pattern.
        if (await db.Runs.AnyAsync(r => r.Status == RunStatus.Queued || r.Status == RunStatus.Running, ct))
            return "An optimisation run is waiting or running and may use this pattern. Wait for it to finish, or cancel it.";
        return null;
    }

    private async Task<ObjectResult?> PatternProblemAsync(int? self, DayPatternRequest r, CancellationToken ct)
    {
        const TeachingDays allDays = TeachingDays.Sat | TeachingDays.Sun | TeachingDays.Mon | TeachingDays.Tue | TeachingDays.Wed | TeachingDays.Thu;
        var (code, days, fall, summer) = (r.Code.Trim(), r.Days!.Value, r.ForFallSpring!.Value, r.ForSummer!.Value);
        if ((days & ~allDays) != 0 || days == TeachingDays.None) ModelState.AddModelError(nameof(r.Days), "Choose days from Saturday to Thursday.");
        if (!fall && !summer) ModelState.AddModelError(nameof(r.ForFallSpring), "Choose Fall and Spring, Summer or both.");
        if (!ModelState.IsValid) return (ObjectResult)ValidationProblem(ModelState);

        // HC-012, D-04: two meetings a week in Fall and Spring; the Summer patterns have two or more days.
        var count = BitOperations.PopCount((uint)days);
        if (fall && count != 2)
            return this.RuleViolation("HC-012", nameof(r.Days), "A section meets twice a week in Fall and Spring, so the pattern needs exactly two days (D-04).");
        if (count < 2)
            return this.RuleViolation("HC-012", nameof(r.Days), "A Summer pattern needs at least two days (D-04).");

        var others = await db.DayPatterns.AsNoTracking().Where(p => p.Id != self).ToListAsync(ct);
        if (others.Any(p => string.Equals(p.Code, code, StringComparison.OrdinalIgnoreCase)))
            return this.ConflictProblem($"A day pattern '{code}' already exists.");
        if (others.FirstOrDefault(p => p.SessionDay == TeachingDays.None && p.Days == days && ((p.ForFallSpring && fall) || (p.ForSummer && summer))) is { } same)
            return this.ConflictProblem($"{same.Code} already has these days in the same kind of term.");
        return null;
    }

    private static void Fill(DayPattern p, DayPatternRequest r) =>
        (p.Code, p.Days, p.ForFallSpring, p.ForSummer) = (r.Code.Trim(), r.Days!.Value, r.ForFallSpring!.Value, r.ForSummer!.Value);

    private static DayPatternDto ToDto(DayPattern p) => new(p.Id, p.Code, p.Days, p.ForFallSpring, p.ForSummer, p.SessionDay);

    // ---------- Study plans (FR-010, FR-016, D-12, D-44) ----------

    public sealed record PlanCourseDto(
        int Id, PlanVersion Plan, StudyProgram Program, int YearLevel, string Semester, bool IsElective, int CourseGroupId, string Label, string Title);

    /// <summary><c>Semester</c>: "Y2-S1" or "Y2-S2", with the same year as <c>YearLevel</c>, or "Summer".</summary>
    public sealed record PlanCourseRequest(
        [Required] PlanVersion? Plan, [Required] StudyProgram? Program, [Required, Range(1, 4)] int? YearLevel,
        [Required] string Semester, [Required] bool? IsElective, [Required] int? CourseGroupId, bool Confirm = false);

    [HttpGet("plans")]
    public async Task<List<PlanCourseDto>> GetPlans([FromQuery] PlanVersion? plan, [FromQuery] StudyProgram? program, CancellationToken ct) =>
        await PlanRows(db.PlanCourses.Where(p => (plan == null || p.Plan == plan) && (program == null || p.Program == program))).ToListAsync(ct);

    [Authorize(Policy = Policies.Admin)]
    [HttpPost("plans")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, ManagementResults.ProblemJson)]
    public async Task<ActionResult<PlanCourseDto>> AddPlanCourse(PlanCourseRequest request, CancellationToken ct)
    {
        await using var tx = await db.BeginSettingsChangeAsync(ct);
        if (await PlanProblemAsync(null, request, ct) is { } problem) return problem;
        var row = new PlanCourse();
        Fill(row, request);
        var affected = await db.WithClashGroupAsync([(row.Plan, row.YearLevel)], [row.CourseGroupId], ct);
        if (await this.NeedsConfirmationAsync(affected, request.Confirm, ct) is { } conflict) return conflict;

        db.PlanCourses.Add(row);
        await RemovalRecords.AddedAsync(db, RemovedItemKind.PlanCourse, row.CourseGroupId, code: Key(row), ct: ct);   // D-52
        await SavePlansAsync(tx, ct);
        return Created((string?)null, await PlanRows(db.PlanCourses.Where(p => p.Id == row.Id)).SingleAsync(ct));
    }

    [Authorize(Policy = Policies.Admin)]
    [HttpPut("plans/{id:int}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, ManagementResults.ProblemJson)]
    public async Task<ActionResult<PlanCourseDto>> UpdatePlanCourse(int id, PlanCourseRequest request, CancellationToken ct)
    {
        await using var tx = await db.BeginSettingsChangeAsync(ct);
        if (await db.PlanCourses.SingleOrDefaultAsync(p => p.Id == id, ct) is not { } row) return NotFound();
        if (await PlanProblemAsync(id, request, ct) is { } problem) return problem;

        var (before, course, key) = ((row.Plan, row.Program, row.YearLevel, row.CourseGroupId, row.IsElective), row.CourseGroupId, Key(row));
        Fill(row, request);
        // Moving a course between the semesters of one year changes no clash group (D-44).
        if (before != (row.Plan, row.Program, row.YearLevel, row.CourseGroupId, row.IsElective))
        {
            var affected = await db.WithClashGroupAsync([(before.Plan, before.YearLevel), (row.Plan, row.YearLevel)], [course, row.CourseGroupId], ct);
            if (await this.NeedsConfirmationAsync(affected, request.Confirm, ct) is { } conflict) return conflict;
        }
        if ((course, key) != (row.CourseGroupId, Key(row)))   // D-52: re-import doesn't put it back in the old place
        {
            await RemovalRecords.RemovedAsync(db, RemovedItemKind.PlanCourse, course, code: key, by: User.Identity?.Name, ct: ct);
            await RemovalRecords.AddedAsync(db, RemovedItemKind.PlanCourse, row.CourseGroupId, code: Key(row), ct: ct);
        }
        await SavePlansAsync(tx, ct);
        return await PlanRows(db.PlanCourses.Where(p => p.Id == id)).SingleAsync(ct);
    }

    /// <summary>Takes the course out of the plan; the course itself stays. Re-import does not add it back (D-52).</summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpDelete("plans/{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
    public async Task<IActionResult> DeletePlanCourse(int id, [FromQuery] bool confirm, CancellationToken ct)
    {
        await using var tx = await db.BeginSettingsChangeAsync(ct);
        if (await db.PlanCourses.SingleOrDefaultAsync(p => p.Id == id, ct) is not { } row) return NotFound();
        var affected = await db.WithClashGroupAsync([(row.Plan, row.YearLevel)], [row.CourseGroupId], ct);
        if (await this.NeedsConfirmationAsync(affected, confirm, ct) is { } conflict) return conflict;
        db.PlanCourses.Remove(row);
        await RemovalRecords.RemovedAsync(db, RemovedItemKind.PlanCourse, row.CourseGroupId, code: Key(row), by: User.Identity?.Name, ct: ct);
        await SavePlansAsync(tx, ct);
        return NoContent();
    }

    private async Task SavePlansAsync(IDbContextTransaction tx, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        await new GeneratedClashGroups(db).RebuildAsync(ct);   // FR-016, D-44; manual groups stay
        await tx.CommitAsync(ct);
    }

    private static string Key(PlanCourse p) => RemovalRecords.PlanKey(p.Plan, p.Program, p.Semester);

    private async Task<ObjectResult?> PlanProblemAsync(int? self, PlanCourseRequest r, CancellationToken ct)
    {
        if (!Enum.IsDefined(r.Plan!.Value)) ModelState.AddModelError(nameof(r.Plan), "Plan must be Plan2022 or Plan2026 (D-12).");
        if (!Enum.IsDefined(r.Program!.Value)) ModelState.AddModelError(nameof(r.Program), "Unknown program.");
        var semester = r.Semester.Trim();
        if (semester != "Summer" && semester != $"Y{r.YearLevel}-S1" && semester != $"Y{r.YearLevel}-S2")
            ModelState.AddModelError(nameof(r.Semester), $"Semester must be Y{r.YearLevel}-S1, Y{r.YearLevel}-S2 or Summer.");
        var course = await db.CourseGroups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == r.CourseGroupId, ct);
        if (course is null) ModelState.AddModelError(nameof(r.CourseGroupId), $"Course {r.CourseGroupId} does not exist.");
        if (!ModelState.IsValid) return (ObjectResult)ValidationProblem(ModelState);

        if (course!.IsPlaceholder)
            return this.RuleViolation("HC-029", nameof(r.CourseGroupId),
                $"{course.Label} is taught by another school; its clash groups come from the placeholder file (D-09).");
        if (await db.PlanCourses.AnyAsync(p => p.Id != self && p.Plan == r.Plan && p.Program == r.Program && p.Semester == semester && p.CourseGroupId == r.CourseGroupId, ct))
            return this.ConflictProblem($"{course.Label} is already in {semester} of this plan.");
        return null;
    }

    private static void Fill(PlanCourse p, PlanCourseRequest r) =>
        (p.Plan, p.Program, p.YearLevel, p.Semester, p.IsElective, p.CourseGroupId) =
        (r.Plan!.Value, r.Program!.Value, r.YearLevel!.Value, r.Semester.Trim(), r.IsElective!.Value, r.CourseGroupId!.Value);

    private IQueryable<PlanCourseDto> PlanRows(IQueryable<PlanCourse> rows) =>
        from p in rows.AsNoTracking()
        join g in db.CourseGroups on p.CourseGroupId equals g.Id
        orderby p.Plan, p.Program, p.YearLevel, p.Semester, p.IsElective, g.Label, p.Id
        select new PlanCourseDto(p.Id, p.Plan, p.Program, p.YearLevel, p.Semester, p.IsElective, g.Id, g.Label, g.Title);

    // ---------- Program names (FR-010) ----------

    public sealed record ProgramDto(StudyProgram Program, string Name);
    public sealed record ProgramNameRequest([Required, StringLength(200)] string Name);

    [HttpGet("programs")]
    public async Task<List<ProgramDto>> GetPrograms(CancellationToken ct) =>
        await db.Programs.AsNoTracking().OrderBy(p => p.Program).Select(p => new ProgramDto(p.Program, p.Name)).ToListAsync(ct);

    /// <summary>Changes only the display name; the short code (CS, CYS, DSAI) stays. Adding a program is future work (D-83).</summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpPut("programs/{program}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
    public async Task<ActionResult<ProgramDto>> RenameProgram(StudyProgram program, ProgramNameRequest request, CancellationToken ct)
    {
        await using var tx = await db.BeginSettingsChangeAsync(ct);
        if (await db.Programs.SingleOrDefaultAsync(p => p.Program == program, ct) is not { } row) return NotFound();
        var name = request.Name.Trim();
        var lower = name.ToLower();
        if (await db.Programs.AnyAsync(p => p.Program != program && p.Name.ToLower() == lower, ct))
            return this.ConflictProblem($"Another program is already called '{name}'.");
        row.Name = name;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new ProgramDto(row.Program, row.Name);
    }
}
