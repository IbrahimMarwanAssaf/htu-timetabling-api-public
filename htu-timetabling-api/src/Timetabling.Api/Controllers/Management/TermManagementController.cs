using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Auth;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Import.Placeholders;

namespace Timetabling.Api.Controllers.Management;

/// <summary>
/// Creates a term (D-01, D-38) and pre-fills its offering from the same kind of term one year earlier (FE-07; FR-050,
/// D-11). Every new term starts with eligible courses and provisional form answers, pre-filled or not (D-55, D-61,
/// <see cref="NewTermStart"/>).
/// Planning sizes and extra seats stay empty: they belong to one term's students and sections (D-11, D-20). The list is <c>GET /api/terms</c>.
/// </summary>
[Authorize(Policy = Policies.AdminOrDean)]
[ApiController]
[Route("api/terms")]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
public class TermManagementController(TimetablingDbContext db) : ControllerBase
{
    /// <summary>
    /// <c>AcademicYearStart</c> is the starting year, e.g. 2027 for 2027/28 (D-38); for Spring and Summer too, so
    /// "Summer 2025/26" has 2025. The range only catches typing mistakes; it is not an HTU rule.
    /// </summary>
    public sealed record TermCreateRequest([Required, EnumDataType(typeof(TermKind))] TermKind? Kind, [Required, Range(2000, 2099)] int? AcademicYearStart);

    /// <summary>
    /// <c>IsPlaceholder</c>: a course of another school (HC-029). Its sections are copied, but not last year's agreed times and
    /// halls: until the new ones are entered, the system proposes the times (D-09).
    /// </summary>
    public sealed record PrefilledCourseDto(int OfferingId, int CourseGroupId, string Label, string Title, int SectionCount, bool IsPlaceholder);

    /// <summary>
    /// What was copied, and from which term (<c>SourceTerm</c>). <c>Start</c>: what pre-filling added to the eligible
    /// courses and form answers. Usually all 0, because the term got them when it was created (D-61).
    /// <c>OtherSchools</c>: the estimated courses that were included on request, and those left out (D-85); null if not asked for.
    /// The included ones are also in <c>Courses</c> and in the two counts.
    /// </summary>
    public sealed record OfferingPrefillDto(
        TermsController.TermDto Term, TermsController.TermDto SourceTerm, int CourseGroupCount, int SectionCount, List<PrefilledCourseDto> Courses,
        NewTermStart.Result Start, EstimatedCourseOffer.EstimateOffer? OtherSchools);

    /// <summary>The new term and the eligible courses and form answers it starts with (D-55, D-61).</summary>
    public sealed record TermCreatedDto(int Id, string Name, TermKind Kind, int AcademicYearStart, NewTermStart.Result Start);

    [HttpGet("{id:int}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<TermsController.TermDto>> Get(int id, CancellationToken ct) =>
        await db.Terms.FindAsync([id], ct) is { } term ? ToDto(term) : NotFound();

    /// <summary>
    /// Creates a term without an offering; its name follows from the kind and year, e.g. "Fall 2027/28" (D-38). It
    /// starts with the eligible courses and form answers of earlier terms, so courses added by hand have instructors (D-61).
    /// </summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpPost]
    [ProducesResponseType<TermCreatedDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ManagementResults.ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
    public async Task<ActionResult<TermCreatedDto>> Create(TermCreateRequest request, CancellationToken ct)
    {
        var (kind, year) = (request.Kind!.Value, request.AcademicYearStart!.Value);
        var term = new Term { Kind = kind, AcademicYearStart = year, Name = TermName(kind, year) };
        if (await db.Terms.AnyAsync(t => (t.Kind == kind && t.AcademicYearStart == year) || t.Name == term.Name, ct))
            return this.ConflictProblem($"The term {term.Name} already exists.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);   // the term and its start: everything or nothing
        db.Terms.Add(term);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.IsUniqueViolation())
        {
            return this.ConflictProblem($"The term {term.Name} already exists.");
        }
        var start = await new NewTermStart(db).CreatedAsync(term, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = term.Id }, new TermCreatedDto(term.Id, term.Name, term.Kind, term.AcademicYearStart, start));
    }

    /// <summary>
    /// What <c>includeOtherSchools=true</c> would add when this term is pre-filled: the estimated courses of other schools
    /// with their sections, and those left out with the reason (D-85, D-79). <c>available: false</c> = nothing to add, with the reason.
    /// </summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpGet("{id:int}/other-school-courses")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<EstimatedCourseOffer.EstimateOffer>> OtherSchoolCourses(int id, CancellationToken ct) =>
        await db.Terms.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct) is { } term ? await new EstimatedCourseOffer(db).ForAsync(term, ct) : NotFound();

    /// <summary>
    /// Fills the term's empty offering from the same kind of term one year earlier (FR-050, D-11). Refused (409) if the
    /// term already has an offering, so the administrator's edits are never overwritten (D-52), or if there is no
    /// earlier term with an offering to copy from. The administrator then edits the result on the Offering screen.
    /// <c>includeOtherSchools=true</c> also copies the estimated courses of other schools (D-85); refused (409) if there are none.
    /// Without it, no estimated course is copied.
    /// </summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpPost("{id:int}/prefill-offering")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
    public async Task<ActionResult<OfferingPrefillDto>> PrefillOffering(int id, CancellationToken ct, [FromQuery] bool includeOtherSchools = false)
    {
        var term = await db.Terms.FindAsync([id], ct);
        if (term is null) return NotFound();
        // Placeholders may be entered from their file first (FR-056): they neither block pre-filling nor are they copied over.
        if (await db.Offerings.AnyAsync(o => o.TermId == id && !o.CourseGroup!.IsPlaceholder, ct)) return AlreadyOffered(term);

        var sourceYear = term.AcademicYearStart - 1;
        var source = await db.Terms.PrefillSourceAsync(term, ct);
        if (source is null)
            return this.ConflictProblem(
                $"There is no {TermName(term.Kind, sourceYear)} term to copy from. Nothing was copied; add the courses on the Offering screen.");

        var courses = await db.Offerings.AsNoTracking().Where(o => o.TermId == source.Id && !(o.CourseGroup!.IsPlaceholder && o.CourseGroup.Title.StartsWith(PlaceholderEstimator.Mark)) && !db.Offerings.Any(x => x.TermId == id && x.CourseGroupId == o.CourseGroupId)).OrderBy(o => o.CourseGroup!.Label)
            .Select(o => new { o.CourseGroupId, o.CourseGroup!.Label, o.CourseGroup.Title, SectionCount = o.Sections.Count(s => s.IsActive), o.CourseGroup.IsPlaceholder })
            .Where(c => c.SectionCount > 0)                       // D-83: deactivated sections are not carried into a new term
            .ToListAsync(ct);
        if (courses.Count == 0)
            return this.ConflictProblem(
                $"{source.Name} has no offering to copy from. Nothing was copied; add the courses on the Offering screen.");

        EstimatedCourseOffer.EstimateOffer? others = null;               // D-85: only on request
        if (includeOtherSchools)
        {
            others = await new EstimatedCourseOffer(db).ForAsync(term, ct);
            if (!others.Available) return this.ConflictProblem($"{others.Reason} Nothing was copied.");
            foreach (var c in others.Courses)
            {
                courses.Add(new { c.CourseGroupId, c.Label, c.Title, c.SectionCount, IsPlaceholder = true });
                await RemovalRecords.AddedAsync(db, RemovedItemKind.PlaceholderOffering, c.CourseGroupId, termId: id, ct: ct);   // asked for again (D-52)
            }
        }

        // D-11: the number of sections is copied, not the sections themselves, so they are numbered 1…n and have no
        // planning size, extra seats (D-20: approved per section) or provenance. A placeholder's agreed times and halls belong
        // to one term too (HC-029, D-09).
        var offerings = courses.Select(c => new Offering
        {
            TermId = id, CourseGroupId = c.CourseGroupId,
            Sections = Enumerable.Range(1, c.SectionCount).Select(n => new Section { Number = n }).ToList(),
        }).ToList();
        db.Offerings.AddRange(offerings);
        var start = await new NewTermStart(db).PrefilledAsync(term, source, ct);   // D-55, D-61
        try
        {
            await db.SaveChangesAsync(ct);                        // one transaction: everything or nothing
        }
        catch (DbUpdateException e) when (e.IsUniqueViolation())
        {
            return AlreadyOffered(term);                          // two requests at once
        }

        return new OfferingPrefillDto(ToDto(term), ToDto(source), courses.Count, courses.Sum(c => c.SectionCount),
            courses.Zip(offerings, (c, o) => new PrefilledCourseDto(o.Id, c.CourseGroupId, c.Label, c.Title, c.SectionCount, c.IsPlaceholder)).ToList(), start, others);
    }

    private ObjectResult AlreadyOffered(Term term) =>
        this.ConflictProblem($"{term.Name} already has an offering. It is not overwritten; edit it on the Offering screen (D-52).");

    /// <summary>The pattern of the imported terms: "Fall 2026/27" (D-38).</summary>
    private static string TermName(TermKind kind, int yearStart) => $"{kind} {yearStart}/{(yearStart + 1) % 100:00}";

    private static TermsController.TermDto ToDto(Term t) => new(t.Id, t.Name, t.Kind, t.AcademicYearStart);
}
