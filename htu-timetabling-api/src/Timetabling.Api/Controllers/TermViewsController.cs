using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Auth;
using Timetabling.Domain;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Export;
using Timetabling.Infrastructure.Identity;

namespace Timetabling.Api.Controllers;

/// <summary>
/// Reads per term: the Dean's comparison baseline (D-60), and of the published timetable its student groups (D-62) and the
/// reduced download (D-57, D-83).
/// </summary>
[ApiController]
[Route("api/terms/{termId:int}")]
public class TermViewsController(TimetablingDbContext db) : ControllerBase
{
    /// <summary>A1–A6 under the same names as <see cref="VersionsController.AcceptanceDto"/>, without the soft penalty (D-60 opens A1–A6 only).</summary>
    public sealed record BaselineFiguresDto(
        int A1HardViolations, IReadOnlyDictionary<string, int> A1HardByRule, bool A1Pass,
        int A2DoubleBookings, bool A2Pass,
        int A3SectionsWithPreference, int A3SectionsInPreferredSlot, double A3PreferredShare, bool A3Pass,
        int A4SaturdayBreaches, int A4InstructorsNoSaturday, bool A4Pass,
        int A5Unassigned, bool A5Pass,
        double? A6RunSeconds, bool? A6Pass);

    public sealed record BaselineDto(string Label, BaselineFiguresDto Figures);

    /// <summary>
    /// A1–A6 of the term's imported manual draft, the baseline of the comparison (D-60, FR-039, RPT-011). The Dean may
    /// not open that version (D-51), so the answer holds no version ID or name. 404 when the term has no imported draft.
    /// </summary>
    [Authorize(Policy = Policies.AdminOrDean)]
    [HttpGet("baseline")]
    [ProducesResponseType<BaselineDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<ActionResult<BaselineDto>> GetBaseline(int termId, [FromQuery] int? templateId, CancellationToken ct)
    {
        // Deliberately not VisibleTo(User): D-60 is the exception to D-51, for these figures only.
        var draft = await db.TimetableVersions.AsNoTracking().Where(v => v.TermId == termId && v.Origin == VersionOrigin.Import)
            .OrderBy(v => v.CreatedAt).Select(v => (Guid?)v.Id).FirstOrDefaultAsync(ct);
        if (draft is not { } id) return Problem(statusCode: 404, title: "No baseline", detail: "This term has no imported manual draft to compare with.");
        if (templateId is not null && !await db.ConstraintTemplates.AnyAsync(t => t.Id == templateId, ct))
            return Problem(statusCode: 404, title: "Template not found");

        var a = await VersionsController.MeasureAsync(db, id, termId, runSeconds: null, templateId, ct);
        return new BaselineDto("Imported manual draft", new BaselineFiguresDto(
            a.A1HardViolations, a.A1HardByRule, a.A1Pass, a.A2DoubleBookings, a.A2Pass,
            a.A3SectionsWithPreference, a.A3SectionsInPreferredSlot, a.A3PreferredShare, a.A3Pass,
            a.A4SaturdayBreaches, a.A4InstructorsNoSaturday, a.A4Pass, a.A5Unassigned, a.A5Pass, a.A6RunSeconds, a.A6Pass));
    }

    public sealed record PublishedCourseDto(int CourseGroupId, string Label, string Title);
    public sealed record PublishedGroupDto(string Name, StudyProgram Program, int YearLevel, PlanVersion Plan, List<PublishedCourseDto> Courses);

    /// <summary>
    /// The student groups of the term's Published version (D-62, FR-049): program, year, plan and the group's courses
    /// that have sections in that version. Only groups active in the term (D-12); a group without such a course is left
    /// out. 404 when nothing is published, for every role.
    /// </summary>
    [Authorize(Policy = Policies.AllRoles)]
    [HttpGet("published-groups")]
    [ProducesResponseType<List<PublishedGroupDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<ActionResult<List<PublishedGroupDto>>> GetPublishedGroups(int termId, CancellationToken ct)
    {
        var term = await db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Id == termId, ct);
        var published = await db.TimetableVersions.Where(v => v.TermId == termId && v.Status == VersionStatus.Published)
            .Select(v => (Guid?)v.Id).SingleOrDefaultAsync(ct);   // at most one per term (D-51)
        if (term is null || published is null) return Problem(statusCode: 404, title: "Nothing published", detail: "This term has no published timetable.");

        var scheduled = (await db.Assignments.Where(a => a.VersionId == published)
            .Join(db.Offerings, a => a.Section!.OfferingId, o => o.Id, (a, o) => o.CourseGroupId).Distinct().ToListAsync(ct)).ToHashSet();
        return (await db.ClashGroups.AsNoTracking().Include(g => g.Courses).ToListAsync(ct))
            .Where(g => !g.IsManual && ClashGroupSelection.IsActive(g, term))   // a manual group (FR-016) is a rule, not a program and year
            .OrderBy(g => g.Program).ThenBy(g => g.YearLevel).ThenBy(g => g.Plan).ThenBy(g => g.Name, StringComparer.Ordinal)
            .Select(g => new PublishedGroupDto(g.Name, g.Program, g.YearLevel, g.Plan,
                g.Courses.Where(c => scheduled.Contains(c.Id)).OrderBy(c => c.Label, StringComparer.Ordinal)
                    .Select(c => new PublishedCourseDto(c.Id, c.Label, c.Title)).ToList()))
            .Where(g => g.Courses.Count > 0)
            .ToList();
    }

    /// <summary>
    /// The term's Published timetable as an Excel file, for every role (FR-047, RPT-013, D-57, D-83): course, section, days,
    /// time, hall and instructor; no version name, run data, locks or internal figures (D-77). <c>mine=true</c>: only the
    /// signed-in instructor's sections, 403 for the other roles. 404 when nothing is published.
    /// </summary>
    [Authorize(Policy = Policies.AllRoles)]
    [HttpGet("published-timetable/export.xlsx")]
    [ProducesResponseType<Stream>(StatusCodes.Status200OK, ExportedFile.ContentType)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public Task<IActionResult> ExportPublishedExcel(int termId, [FromQuery] bool mine, CancellationToken ct) =>
        ExportPublishedAsync(termId, mine, ExportFormat.Excel, ExportedFile.ContentType, ct);

    /// <summary>The same reduced download as a PDF (FR-047, RPT-013, D-57, D-83).</summary>
    [Authorize(Policy = Policies.AllRoles)]
    [HttpGet("published-timetable/export.pdf")]
    [ProducesResponseType<Stream>(StatusCodes.Status200OK, ExportedFile.PdfContentType)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public Task<IActionResult> ExportPublishedPdf(int termId, [FromQuery] bool mine, CancellationToken ct) =>
        ExportPublishedAsync(termId, mine, ExportFormat.Pdf, ExportedFile.PdfContentType, ct);

    private async Task<IActionResult> ExportPublishedAsync(int termId, bool mine, ExportFormat format, string contentType, CancellationToken ct)
    {
        int? instructorId = null;
        if (mine)
        {
            // The instructor comes from the signed-in account, never from the request.
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (User.IsInRole(AppRoles.Instructor))
                instructorId = await db.Users.Where(u => u.Id == userId).Select(u => u.InstructorId).SingleOrDefaultAsync(ct);
            if (instructorId is null)
                return Problem(statusCode: 403, title: "Only for instructors", detail: "'My sections' needs an instructor account that is linked to an instructor.");
        }
        var file = await new TimetableExporter(db).ExportPublishedAsync(termId, format, instructorId, DateTimeOffset.UtcNow, ct);
        return file is null
            ? Problem(statusCode: 404, title: "Nothing published", detail: "This term has no published timetable.")
            : File(file.Content, contentType, file.FileName);
    }
}
