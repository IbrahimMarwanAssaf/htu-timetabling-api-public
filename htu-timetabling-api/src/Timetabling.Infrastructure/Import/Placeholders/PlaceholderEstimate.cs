using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Infrastructure.Import.Placeholders;

/// <summary>
/// One other-school course of a Fall plan semester, taken from the study plans (D-79, D-09): the 2026 plan
/// (<c>SourceData/Study plans/2026/*.xlsx</c>) for year 1 and the 2022 plan (<c>Benchmark/_build/r3/xref.json</c>, read from
/// the 2022 PDFs) for years 2–4, as <see cref="ClashGroupSelection"/> decides for Fall 2026/27. Derivation:
/// <c>Analysis/Placeholder_Estimate_Fall2026-27.md</c>.
/// </summary>
public sealed record EstimatedCourse(
    string Label, string Title, string Code, PlanVersion Plan, string Semester, IReadOnlyList<StudyProgram> Programs, bool Bootcamp = false)
{
    public int YearLevel => Semester[1] - '0';
}

/// <summary>A course with its estimated number of sections and how it was computed, or the reason it can't be estimated.</summary>
public sealed record PlaceholderEstimate(EstimatedCourse Course, int Sections, IReadOnlyList<string> Steps, string? Problem);

/// <summary>
/// Estimates the number of sections of the other-school courses of a Fall term (D-79, spec v1.31): for each program
/// sharing the course, the SCI course with the largest section count in the same plan semester of the term; the estimate
/// is the sum of these SCI courses' counts, each SCI course counted once even when several programs share it; a course
/// shared with Fundamentals of Computing takes FoC's count. No other number is used.
/// </summary>
public sealed class PlaceholderEstimator(TimetablingDbContext db)
{
    /// <summary>Every label and title carries the mark, so the estimate is never taken for agreed data (D-79).</summary>
    public const string Mark = "Estimate (D-79)";
    public const string FoCLabel = "FoC";

    private static readonly StudyProgram[] All = [StudyProgram.CS, StudyProgram.CYS, StudyProgram.DSAI];

    private static EstimatedCourse Course(string label, string name, string code, PlanVersion plan, string semester, bool bootcamp = false) =>
        new($"{label} (est.)", $"{Mark}: {name}", code, plan, semester, All, bootcamp);

    /// <summary>
    /// The D-09 courses of the Fall semester of each year level active in Fall 2026/27 (Y1: 2026 plan; Y2–Y4: 2022 plan).
    /// Left out (D-79): electives, Community Service, workshops, apprenticeships and SCI courses (FoC). Y4-S1 of the 2022
    /// plan has only apprenticeships and the SCI capstone, so it has none.
    /// </summary>
    public static readonly IReadOnlyList<EstimatedCourse> Fall2026 =
    [
        Course("Eng. Pre-Int.", "English Pre-Intermediate Intensive + Lab", "30301121", PlanVersion.Plan2026, "Y1-S1"),
        Course("Military Sc.", "Military Sciences", "30302129", PlanVersion.Plan2026, "Y1-S1"),
        Course("Arabic", "Arabic Language & Communication Skills", "30301111", PlanVersion.Plan2026, "Y1-S1"),
        Course("Prof. Skills", "Professional Skills", "40302111", PlanVersion.Plan2026, "Y1-S1"),
        Course("Func. Maths", "Functional Maths", "30303111", PlanVersion.Plan2026, "Y1-S1"),
        Course("STEM Lab 1", "STEM Lab 1", "30303121", PlanVersion.Plan2026, "Y1-S1"),
        Course("Eng. Upper-Int.", "English Upper-Intermediate", "30301123", PlanVersion.Plan2022, "Y2-S1"),
        Course("Bootcamp", "Entrepreneurship Bootcamp", "40302231", PlanVersion.Plan2022, "Y3-S1", bootcamp: true),
    ];

    /// <summary>The courses whose plan is the one the term uses for their year level (D-12); others would block nobody.</summary>
    public static IEnumerable<EstimatedCourse> NotActive(IEnumerable<EstimatedCourse> courses, Term term) =>
        courses.Where(c => term.Kind != TermKind.Fall || !c.Semester.EndsWith("-S1", StringComparison.Ordinal)
                           || ClashGroupSelection.PlanFor(c.YearLevel, term.AcademicYearStart) != c.Plan);

    public async Task<List<PlaceholderEstimate>> EstimateAsync(Term term, IEnumerable<EstimatedCourse> courses, CancellationToken ct = default)
    {
        // Required SCI courses of the plans with their number of sections in this term.
        var rows = await db.PlanCourses.AsNoTracking()
            .Where(p => !p.IsElective)
            .Join(db.Offerings.Where(o => o.TermId == term.Id && !o.CourseGroup!.IsPlaceholder),
                p => p.CourseGroupId, o => o.CourseGroupId,
                (p, o) => new { p.Plan, p.Program, p.Semester, o.CourseGroup!.Label, Sections = o.Sections.Count(s => s.IsActive) })   // D-83
            .Where(x => x.Sections > 0)
            .ToListAsync(ct);

        var result = new List<PlaceholderEstimate>();
        foreach (var c in courses)
        {
            var same = rows.Where(r => r.Plan == c.Plan && r.Semester == c.Semester && c.Programs.Contains(r.Program)).ToList();
            if (same.FirstOrDefault(r => r.Label == FoCLabel) is { } foc)
            {
                result.Add(new(c, foc.Sections, [$"shared with {FoCLabel} ({c.Plan:D} plan {c.Semester}): {FoCLabel} has {foc.Sections} sections"], null));
                continue;
            }
            var steps = new List<string>();
            var missing = new List<StudyProgram>();
            var chosen = new Dictionary<string, int>(StringComparer.Ordinal);   // SCI course → sections, each counted once (v1.31)
            foreach (var program in c.Programs)
            {
                var largest = same.Where(r => r.Program == program).OrderByDescending(r => r.Sections).ThenBy(r => r.Label, StringComparer.Ordinal).FirstOrDefault();
                if (largest is null) { missing.Add(program); continue; }
                steps.Add($"{program}: largest {largest.Label} = {largest.Sections}");
                chosen[largest.Label] = largest.Sections;
            }
            var total = chosen.Values.Sum();
            result.Add(missing.Count > 0
                ? new(c, 0, steps, $"no SCI course of the {c.Plan:D} plan {c.Semester} is offered in {term.Name} for {string.Join(", ", missing)}; D-79 doesn't cover this")
                : new(c, total, [.. steps, $"sum of {string.Join(" + ", chosen.Select(x => $"{x.Key} {x.Value}"))}, each counted once = {total}"], null));
        }
        return result;
    }

    /// <summary>The placeholder file the estimate stands for: times proposed by the system (D-09 b), sizes unknown, no hall.</summary>
    public static PlaceholderFile ToFile(IEnumerable<PlaceholderEstimate> estimates) => new(false, estimates.Select(e => new PlaceholderCourse(
            e.Course.Label, e.Course.Title, PlaceholderMode.Proposed, e.Course.Bootcamp ? 2 : 1,
            e.Course.Programs.Select(p => new PlaceholderGroup(p, (int)e.Course.Plan, e.Course.YearLevel)).ToList(),
            Enumerable.Range(1, e.Sections).Select(n => new PlaceholderSection(n)).ToList())
        { Codes = [e.Course.Code], Bootcamp = e.Course.Bootcamp }).ToList());
}
