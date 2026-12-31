using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Import.Reference;
using Timetabling.Infrastructure.Import.Workbook;
using Microsoft.AspNetCore.Authorization;
using Timetabling.Api.Auth;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Api.Controllers.Management;

/// <summary>
/// Course group adding and editing (FE-06; FR-011, FR-052, FR-053, D-13, D-19, D-20, D-39, D-40, D-83). The label never changes,
/// because the workbook import maps cells by label. The list is <c>GET /api/course-groups</c>.
/// </summary>
[Authorize(Policy = Policies.AdminOrDean)]
[ApiController]
[Route("api/course-groups")]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ManagementResults.ProblemJson)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, ManagementResults.ProblemJson)]
public class CourseGroupManagementController(TimetablingDbContext db) : ControllerBase
{
    /// <summary>
    /// The whole editable state of a course group. The section limit follows from <c>Pearson</c> (D-20).
    /// <c>MeetingSlots</c>: 1 = 90 minutes, 2 = 3-hour block (D-39, HC-013). <c>FixedHallIds</c>: if not empty, the
    /// course may only use these halls (HC-021, HC-022). <c>Codes</c>: the catalogue codes served by one section (D-13).
    /// </summary>
    public sealed record CourseGroupUpdateRequest(
        [Required, StringLength(300)] string Title,
        [Required] PearsonLevel? Pearson,
        [Required] bool? NeedsComputers,
        [Required] bool? IsOnline,
        [Required] int? MeetingSlots,
        [Required, MinLength(1)] string[] Codes,
        [Required] int[] FixedHallIds);

    /// <summary>
    /// A new course (FR-011) = a new group of codes (D-13). <c>Label</c>: the short name used in the workbooks; it can't be changed
    /// later. <c>IsTimetabled</c> false = no time, hall or load (D-08, HC-026). Fixed halls are set afterwards with PUT.
    /// </summary>
    public sealed record CourseGroupCreateRequest(
        [Required, StringLength(100)] string Label,
        [Required, StringLength(300)] string Title,
        [Required] PearsonLevel? Pearson,
        [Required] bool? NeedsComputers,
        [Required] bool? IsOnline,
        [Required] int? MeetingSlots,
        [Required] bool? IsTimetabled,
        [Required, MinLength(1)] string[] Codes);

    public sealed record FixedHallDto(int Id, string Code);

    /// <summary>
    /// <c>ClashGroupCount</c>: the clash groups the course is in. 0 = none, so its clashes with other courses are <b>not checked</b>
    /// (HC-024): so it is for a new course until a study plan or a manual clash group has it (D-15, D-83).
    /// </summary>
    public sealed record CourseGroupDetailDto(
        int Id, string Label, string Title, PearsonLevel Pearson, int SectionLimit, bool NeedsComputers, bool IsOnline,
        int MeetingSlots, bool IsTimetabled, string[] Codes, List<FixedHallDto> FixedHalls, bool IsPlaceholder, bool IsBootcamp, int ClashGroupCount);

    [ProducesResponseType(StatusCodes.Status200OK)]
    [HttpGet("{id:int}")]
    public async Task<ActionResult<CourseGroupDetailDto>> Get(int id, CancellationToken ct) =>
        await LoadAsync(id, ct) is { } dto ? dto : NotFound();

    /// <summary>
    /// Adds a course, which is the same as a group of codes (FR-011, FR-052, D-13, D-83). The section limit follows from
    /// <c>Pearson</c> (D-20). 409 when the label or a code exists already. The course is in no study plan yet and so in no clash
    /// group: its clashes with other courses are not checked until then (<c>clashGroupCount</c> 0, HC-024).
    /// </summary>
    [ProducesResponseType<CourseGroupDetailDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
    [Authorize(Policy = Policies.Admin)]
    [HttpPost]
    public async Task<ActionResult<CourseGroupDetailDto>> Add(CourseGroupCreateRequest request, CancellationToken ct)
    {
        var pearson = request.Pearson!.Value;
        if (!Enum.IsDefined(pearson)) ModelState.AddModelError(nameof(request.Pearson), "Pearson must be None, HNC or HND.");
        var codes = request.Codes.Select(ManagementResults.Clean).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList();
        if (codes.Count == 0) ModelState.AddModelError(nameof(request.Codes), "A course group needs at least one code (D-13).");
        var label = request.Label.Trim();
        // "Name 2" in a workbook cell is section 2 of "Name", so such a label would never be found by the import (FR-020).
        if (MainSheet.LabelOf(label) != label)
            ModelState.AddModelError(nameof(request.Label),
                $"The label can't end in a number or in Su, MO or Th: the workbook import reads '{label}' as a section of '{MainSheet.LabelOf(label)}'.");
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (request.MeetingSlots is not (1 or 2))
            return this.RuleViolation("HC-013", nameof(request.MeetingSlots), "Meeting length must be 1 slot (90 minutes) or 2 slots (3-hour block, D-39).");

        // One new course at a time: codes have no unique index, because groups may share one (D-14).
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE course_groups, course_codes IN SHARE ROW EXCLUSIVE MODE", ct);
        var lowerLabel = label.ToLower();
        if (await db.CourseGroups.Where(g => g.Label.ToLower() == lowerLabel).Select(g => g.Label).FirstOrDefaultAsync(ct) is { } same)
            return this.ConflictProblem($"There is already a course with the label '{same}'.");
        // D-37: the import reads this label as another course.
        if (ImportReference.Load().CanonicalLabel(label) is var canonical && canonical != label)
            return this.ConflictProblem($"'{label}' is another spelling of the course '{canonical}' in the workbooks (D-37).");
        var lowerCodes = codes.Select(c => c.ToLower()).ToList();
        var taken = await db.CourseGroups.SelectMany(g => g.Codes.Where(c => lowerCodes.Contains(c.Code.ToLower())), (g, c) => new { c.Code, g.Label })
            .OrderBy(x => x.Code).ThenBy(x => x.Label).ToListAsync(ct);
        if (taken.Count > 0)
            return this.ConflictProblem($"Already used: {string.Join(", ", taken.Select(t => $"{t.Code} ({t.Label})"))}. " +
                                        "A code belongs to one course; edit that course instead (D-13).");

        var group = new CourseGroup
        {
            Label = label, Title = request.Title.Trim(), Pearson = pearson, SectionLimit = await db.SectionLimitForAsync(pearson, ct),   // D-20, HC-011
            NeedsComputers = request.NeedsComputers!.Value, IsOnline = request.IsOnline!.Value,                         // HC-023, HC-028
            MeetingSlots = request.MeetingSlots.Value, IsTimetabled = request.IsTimetabled!.Value,                      // HC-013, HC-026
            Codes = codes.Select(c => new CourseCode { Code = c }).ToList(),
        };
        db.CourseGroups.Add(group);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = group.Id }, await LoadAsync(group.Id, ct));
    }

    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.Admin)]
    [HttpPut("{id:int}")]
    public async Task<ActionResult<CourseGroupDetailDto>> Update(int id, CourseGroupUpdateRequest request, CancellationToken ct)
    {
        var group = await db.CourseGroups.Include(g => g.Codes).Include(g => g.FixedHalls).SingleOrDefaultAsync(g => g.Id == id, ct);
        if (group is null) return NotFound();

        var pearson = request.Pearson ?? PearsonLevel.None;
        if (request.Pearson is null || !Enum.IsDefined(pearson))
            ModelState.AddModelError(nameof(request.Pearson), "Pearson must be None, HNC or HND.");
        var codes = request.Codes.Select(ManagementResults.Clean).OfType<string>().Distinct().Order().ToList();
        if (codes.Count == 0) ModelState.AddModelError(nameof(request.Codes), "A course group needs at least one code (D-13).");
        var hallIds = request.FixedHallIds.Distinct().ToList();
        var halls = await db.Halls.Where(h => hallIds.Contains(h.Id)).ToListAsync(ct);
        foreach (var missing in hallIds.Except(halls.Select(h => h.Id)))
            ModelState.AddModelError(nameof(request.FixedHallIds), $"Hall {missing} does not exist.");
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        // HC-013, D-39: a meeting is one slot or a 3-hour block of two consecutive slots.
        if (request.MeetingSlots is not (1 or 2))
            return this.RuleViolation("HC-013", nameof(request.MeetingSlots), "Meeting length must be 1 slot (90 minutes) or 2 slots (3-hour block, D-39).");
        // HC-028, D-07: online sections use no hall, so they cannot have fixed halls.
        if (request.IsOnline == true && halls.Count > 0)
            return this.RuleViolation("HC-028", nameof(request.FixedHallIds), "Online courses use no hall (D-07), so they cannot have fixed halls.");
        // HC-023, D-19: a course that needs computers may only be fixed to computer halls.
        if (request.NeedsComputers == true && halls.FirstOrDefault(h => !h.HasComputers) is { } noPc)
            return this.RuleViolation("HC-023", nameof(request.FixedHallIds),
                $"{noPc.Code} has no computers, but the course needs a computer hall (D-19).");

        if (group.IsPlaceholder)
        {
            // HC-029, D-09: another school teaches it; its hall and time are placeholder data, per section and term.
            if (request.NeedsComputers == true || request.IsOnline == true || halls.Count > 0)
                return this.RuleViolation("HC-029", nameof(request.FixedHallIds),
                    "A course of another school has no computer, online or fixed-hall setting here. Its hall is assigned per section in the placeholder file.");
            if (request.MeetingSlots != group.MeetingSlots)
                return this.RuleViolation(group.IsBootcamp ? "HC-027" : "HC-029", nameof(request.MeetingSlots),
                    group.IsBootcamp ? "Bootcamp always has 3-hour blocks (D-06)." : "The meeting length of a placeholder is changed in the placeholder file, together with its times.");
        }

        // HC-011, D-20: a lower limit (Pearson) may not leave planned sections above limit + approved override. Not for placeholders.
        var limit = await db.SectionLimitForAsync(pearson, ct);   // FR-018
        var tooLarge = await db.Sections
            .Where(s => db.Offerings.Any(o => o.Id == s.OfferingId && o.CourseGroupId == id) && s.PlanningSize > limit + s.CapacityOverride)
            .Select(s => new { s.Number, s.PlanningSize, s.CapacityOverride }).ToListAsync(ct);
        if (tooLarge.Count > 0 && !group.IsPlaceholder)
            return this.RuleViolation("HC-011", nameof(request.Pearson),
                $"With a section limit of {limit}, {string.Join(", ", tooLarge.Select(s => $"section {s.Number} ({s.PlanningSize} students, +{s.CapacityOverride})"))} " +
                "would be too large. Lower their planning size first.");

        group.Title = request.Title.Trim();
        group.Pearson = pearson;
        group.SectionLimit = limit;                               // D-20
        group.NeedsComputers = request.NeedsComputers!.Value;     // D-19, D-40, HC-023
        group.IsOnline = request.IsOnline!.Value;                 // D-07, HC-028
        group.MeetingSlots = request.MeetingSlots.Value;          // D-39, HC-013
        // D-52: remember what the administrator removes (re-import skips it) and forget it when it is added back.
        var by = User.Identity?.Name;
        foreach (var removed in group.Codes.Where(c => !codes.Contains(c.Code)).Select(c => c.Code).ToList())
            await RemovalRecords.RemovedAsync(db, RemovedItemKind.CourseCode, id, code: removed, by: by, ct: ct);
        foreach (var added in codes.Where(c => group.Codes.All(x => x.Code != c)))
            await RemovalRecords.AddedAsync(db, RemovedItemKind.CourseCode, id, code: added, ct: ct);
        foreach (var removed in group.FixedHalls.Where(h => halls.All(x => x.Id != h.Id)).Select(h => h.Id).ToList())
            await RemovalRecords.RemovedAsync(db, RemovedItemKind.FixedHall, id, hallId: removed, by: by, ct: ct);
        foreach (var added in halls.Where(h => group.FixedHalls.All(x => x.Id != h.Id)))
            await RemovalRecords.AddedAsync(db, RemovedItemKind.FixedHall, id, hallId: added.Id, ct: ct);

        group.Codes.RemoveAll(c => !codes.Contains(c.Code));      // D-13: codes may be shared by groups (D-14)
        foreach (var code in codes.Where(c => group.Codes.All(x => x.Code != c)))
            group.Codes.Add(new Domain.Entities.CourseCode { Code = code });
        group.FixedHalls.Clear();                                 // HC-021, HC-022
        group.FixedHalls.AddRange(halls);
        await db.SaveChangesAsync(ct);
        return await LoadAsync(id, ct) is { } dto ? dto : NotFound();
    }

    private async Task<CourseGroupDetailDto?> LoadAsync(int id, CancellationToken ct) =>
        await db.CourseGroups.AsNoTracking().Where(g => g.Id == id)
            .Select(g => new CourseGroupDetailDto(g.Id, g.Label, g.Title, g.Pearson, g.SectionLimit, g.NeedsComputers, g.IsOnline,
                g.MeetingSlots, g.IsTimetabled,
                g.Codes.OrderBy(c => c.Code).Select(c => c.Code).ToArray(),
                g.FixedHalls.OrderBy(h => h.Code).Select(h => new FixedHallDto(h.Id, h.Code)).ToList(), g.IsPlaceholder, g.IsBootcamp,
                db.ClashGroups.Count(c => c.Courses.Any(x => x.Id == g.Id))))
            .AsSplitQuery()
            .SingleOrDefaultAsync(ct);
}
