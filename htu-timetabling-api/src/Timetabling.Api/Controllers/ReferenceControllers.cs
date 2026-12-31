using Microsoft.AspNetCore.Authorization;
using Timetabling.Api.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Api.Controllers;

/// <summary>Terms (D-01). Read-only for now.</summary>
[Authorize(Policy = Policies.AllRoles)]
[ApiController]
[Route("api/terms")]
public class TermsController(TimetablingDbContext db) : ControllerBase
{
    public sealed record TermDto(int Id, string Name, TermKind Kind, int AcademicYearStart);

    [HttpGet]
    public async Task<List<TermDto>> GetAll(CancellationToken ct) =>
        await db.Terms.AsNoTracking().OrderByDescending(t => t.AcademicYearStart).ThenBy(t => t.Kind)
            .Select(t => new TermDto(t.Id, t.Name, t.Kind, t.AcademicYearStart)).ToListAsync(ct);
}

/// <summary>Time slots (D-03) and day patterns (D-04) for the timetable grid.</summary>
[Authorize(Policy = Policies.AllRoles)]
[ApiController]
[Route("api/time-grid")]
public class TimeGridController(TimetablingDbContext db) : ControllerBase
{
    public sealed record SlotDto(int Index, string Start, string End, bool IsOverflow);
    /// <summary><c>SessionDay</c>: the day of the Bootcamp 1-hour session (HC-027); None for every other pattern.</summary>
    public sealed record DayPatternDto(int Id, string Code, TeachingDays Days, bool ForFallSpring, bool ForSummer, TeachingDays SessionDay);
    public sealed record TimeGridDto(List<SlotDto> Slots, List<DayPatternDto> DayPatterns);

    [HttpGet]
    public async Task<TimeGridDto> Get(CancellationToken ct)
    {
        var slots = await db.TimeSlots.AsNoTracking().OrderBy(s => s.Index).ToListAsync(ct);
        // The two Bootcamp patterns are listed only once a Bootcamp course exists: no other course can use them (HC-027).
        var patterns = await db.DayPatterns.AsNoTracking()
            .Where(p => p.SessionDay == TeachingDays.None || db.CourseGroups.Any(g => g.IsBootcamp)).OrderBy(p => p.Id)
            .Select(p => new DayPatternDto(p.Id, p.Code, p.Days, p.ForFallSpring, p.ForSummer, p.SessionDay)).ToListAsync(ct);
        return new TimeGridDto(
            slots.Select(s => new SlotDto(s.Index, s.Start.ToString("HH:mm"), s.End.ToString("HH:mm"), s.IsOverflow)).ToList(),
            patterns);
    }
}

/// <summary>Course groups with codes and fixed halls (D-13, D-14, D-19, D-20, D-39, D-40; FR-052).</summary>
[Authorize(Policy = Policies.AllRoles)]
[ApiController]
[Route("api/course-groups")]
public class CourseGroupsController(TimetablingDbContext db) : ControllerBase
{
    public sealed record CourseGroupDto(
        int Id, string Label, string Title, PearsonLevel Pearson, int SectionLimit, bool NeedsComputers, bool IsOnline,
        int MeetingSlots, bool IsTimetabled, string[] Codes, string[] FixedHalls,
        bool IsPlaceholder, bool IsBootcamp);   // taught by another school (HC-029), in a Bootcamp pattern (HC-027)

    [HttpGet]
    public async Task<List<CourseGroupDto>> GetAll(CancellationToken ct) =>
        await db.CourseGroups.AsNoTracking().OrderBy(g => g.Label)
            .Select(g => new CourseGroupDto(g.Id, g.Label, g.Title, g.Pearson, g.SectionLimit, g.NeedsComputers, g.IsOnline,
                g.MeetingSlots, g.IsTimetabled,
                g.Codes.OrderBy(c => c.Code).Select(c => c.Code).ToArray(),
                g.FixedHalls.OrderBy(h => h.Code).Select(h => h.Code).ToArray(), g.IsPlaceholder, g.IsBootcamp))
            .AsSplitQuery()
            .ToListAsync(ct);
}

/// <summary>Student clash groups (D-12, D-15; FR-016). With <c>termId</c>, only the groups active in that term.</summary>
[Authorize(Policy = Policies.AdminOrDean)]
[ApiController]
[Route("api/clash-groups")]
public class ClashGroupsController(TimetablingDbContext db) : ControllerBase
{
    public sealed record ClashGroupDto(int Id, string Name, StudyProgram Program, PlanVersion Plan, int YearLevel, int[] CourseGroupIds, bool IsManual)
    {
        public static ClashGroupDto From(ClashGroup c) =>
            new(c.Id, c.Name, c.Program, c.Plan, c.YearLevel, c.Courses.Select(g => g.Id).Order().ToArray(), c.IsManual);
    }

    [HttpGet]
    public async Task<ActionResult<List<ClashGroupDto>>> GetAll([FromQuery] int? termId, CancellationToken ct)
    {
        var groups = await db.ClashGroups.AsNoTracking().Include(c => c.Courses).OrderBy(c => c.Name).ToListAsync(ct);
        if (termId is not null)
        {
            var term = await db.Terms.FindAsync([termId.Value], ct);
            if (term is null) return NotFound();
            groups = groups.Where(c => ClashGroupSelection.IsActive(c, term)).ToList();
        }
        return groups.Select(ClashGroupDto.From).ToList();
    }
}

/// <summary>Constraint templates with rule settings and weights (FR-054, D-26, D-28).</summary>
[Authorize(Policy = Policies.AdminOrDean)]
[ApiController]
[Route("api/templates")]
public class TemplatesController(TimetablingDbContext db) : ControllerBase
{
    public sealed record RuleDto(string RuleId, bool Enabled, int? Weight);
    public sealed record TemplateDto(int Id, string Name, bool IsDefault, List<RuleDto> Rules);

    [HttpGet]
    public async Task<List<TemplateDto>> GetAll(CancellationToken ct) =>
        await db.ConstraintTemplates.AsNoTracking().OrderByDescending(t => t.IsDefault).ThenBy(t => t.Name)
            .Select(t => new TemplateDto(t.Id, t.Name, t.IsDefault,
                t.Rules.OrderBy(r => r.RuleId).Select(r => new RuleDto(r.RuleId, r.Enabled, r.Weight)).ToList()))
            .ToListAsync(ct);
}
