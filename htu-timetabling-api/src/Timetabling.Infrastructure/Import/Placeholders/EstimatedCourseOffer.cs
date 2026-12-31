using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Infrastructure.Import.Placeholders;

/// <summary>
/// Which estimated other-school courses (D-79) a new Fall term can start with when its offering is pre-filled (D-85,
/// FR-050, FR-056). The courses and their number of sections are those of last year's Fall term that holds the estimate;
/// nothing is estimated again. Only reads.
/// </summary>
public sealed class EstimatedCourseOffer(TimetablingDbContext db)
{
    /// <summary><c>SectionCount</c>: the estimate of last year's term.</summary>
    public sealed record EstimatedOffering(int CourseGroupId, string Label, string Title, int SectionCount);

    /// <summary>A course that is not copied, and why.</summary>
    public sealed record LeftOutEstimate(int CourseGroupId, string Label, string Title, string Reason);

    /// <summary>
    /// <c>Available</c>: at least one course can be copied; otherwise <c>Reason</c> says why not. <c>SourceTermName</c>: the
    /// term whose estimate is used.
    /// </summary>
    public sealed record EstimateOffer(bool Available, string? Reason, int? SourceTermId, string? SourceTermName, int SectionCount,
        List<EstimatedOffering> Courses, List<LeftOutEstimate> LeftOut);

    public async Task<EstimateOffer> ForAsync(Term term, CancellationToken ct = default)
    {
        static EstimateOffer None(string reason) => new(false, reason, null, null, 0, [], []);
        if (term.Kind != TermKind.Fall) return None("The other schools' courses are only estimated for Fall terms (D-79).");

        var year = term.AcademicYearStart - 1;
        // The latest one if several terms of last year hold an estimate.
        var source = await db.Terms.AsNoTracking()
            .Where(t => t.Kind == term.Kind && t.AcademicYearStart == year && t.Id != term.Id
                        && db.Offerings.Any(o => o.TermId == t.Id && o.CourseGroup!.IsPlaceholder && o.CourseGroup.Title.StartsWith(PlaceholderEstimator.Mark)
                                                 && o.Sections.Any(s => s.IsActive)))
            .OrderByDescending(t => t.Id).FirstOrDefaultAsync(ct);
        if (source is null) return None($"No Fall {year}/{(year + 1) % 100:00} term has estimated courses of other schools to copy.");

        var rows = await db.Offerings.AsNoTracking()
            .Where(o => o.TermId == source.Id && o.CourseGroup!.IsPlaceholder && o.CourseGroup.Title.StartsWith(PlaceholderEstimator.Mark))
            .OrderBy(o => o.CourseGroup!.Label)
            .Select(o => new
            {
                o.CourseGroupId, o.CourseGroup!.Label, o.CourseGroup.Title, Sections = o.Sections.Count(s => s.IsActive),   // D-83
                Codes = o.CourseGroup.Codes.Select(c => c.Code).ToList(),
            })
            .Where(o => o.Sections > 0).ToListAsync(ct);
        var ids = rows.Select(r => r.CourseGroupId).ToList();
        var groups = await db.ClashGroups.AsNoTracking().Include(c => c.Courses.Where(g => ids.Contains(g.Id)))
            .Where(c => !c.IsManual && c.Courses.Any(g => ids.Contains(g.Id))).ToListAsync(ct);
        var offered = (await db.Offerings.Where(o => o.TermId == term.Id).Select(o => o.CourseGroupId).ToListAsync(ct)).ToHashSet();
        // Data entered from another school replaces the estimate (D-79): in this term, or in the term pre-filling copies.
        var pastId = await db.Terms.PrefillSourceAsync(term, ct) is { } past ? past.Id : 0;
        var entered = (await db.Offerings
            .Where(o => (o.TermId == term.Id || o.TermId == pastId) && o.CourseGroup!.IsPlaceholder
                        && !o.CourseGroup.Title.StartsWith(PlaceholderEstimator.Mark) && o.Sections.Any(s => s.IsActive))
            .SelectMany(o => o.CourseGroup!.Codes.Select(c => c.Code)).ToListAsync(ct)).ToHashSet();

        var (courses, leftOut) = (new List<EstimatedOffering>(), new List<LeftOutEstimate>());
        foreach (var r in rows)
        {
            var own = groups.Where(c => c.Courses.Any(g => g.Id == r.CourseGroupId)).ToList();
            var reason = offered.Contains(r.CourseGroupId) ? $"{term.Name} already offers it."
                : r.Codes.Any(entered.Contains) ? "The other school's own data for this course is already entered."
                : own.Count > 0 && !own.Any(c => ClashGroupSelection.IsActive(c, term))   // D-12: it would block nobody
                    ? $"It belongs to {string.Join(" and ", own.Select(c => $"year {c.YearLevel} of the {c.Plan:D} study plan").Distinct().Order(StringComparer.Ordinal))}, which is not taught in {term.Name}."
                : null;
            if (reason is null) courses.Add(new(r.CourseGroupId, r.Label, r.Title, r.Sections));
            else leftOut.Add(new(r.CourseGroupId, r.Label, r.Title, reason));
        }
        return new(courses.Count > 0, courses.Count > 0 ? null : $"None of the estimated courses of {source.Name} can be used in {term.Name}.",
            source.Id, source.Name, courses.Sum(c => c.SectionCount), courses, leftOut);
    }
}

public static class PrefillSource
{
    /// <summary>The term pre-filling copies: the same kind one year earlier, the first one made if there are several (D-11).</summary>
    public static Task<Term?> PrefillSourceAsync(this IQueryable<Term> terms, Term term, CancellationToken ct = default) =>
        terms.AsNoTracking().OrderBy(t => t.Id).FirstOrDefaultAsync(t => t.Kind == term.Kind && t.AcademicYearStart == term.AcademicYearStart - 1, ct);
}
