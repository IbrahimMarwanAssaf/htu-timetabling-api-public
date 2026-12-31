using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import.Reference;

namespace Timetabling.Infrastructure.Import;

/// <summary>
/// Step 2a of the importer (FR-020): writes the reference data into the database. Safe to run again, and it never
/// overwrites screen edits (D-52): an existing course group keeps its fields, only missing codes and fixed halls are
/// added (never those the administrator removed: see <see cref="RemovalRecords"/>), and every difference is reported. 
/// Plan courses follow the same rule (D-83); the generated clash groups are rebuilt from the stored plans, manual ones stay.
/// <list type="bullet">
/// <item>Course groups with codes, Pearson level and section limit (D-13, D-14, D-20), computers flag
/// (D-19, D-40), fixed halls (HC-021, HC-022), online (D-07) and meeting length (D-39).</item>
/// <item>Plan courses of the 2022 and 2026 plans, electives included (D-12, Appendix C/D).</item>
/// <item>One clash group per plan × program × year level, electives in their year (D-15, D-44, FR-016, HC-024, HC-030).
/// Which plan is active for a year level in a term is decided by <see cref="ClashGroupSelection"/>.</item>
/// </list>
/// </summary>
public sealed class ReferenceImporter(TimetablingDbContext db)
{
    public const string Source = "import-reference.json";

    /// <summary>Issue kind for a value kept because it differs from the source (D-52: re-import never overwrites edits).</summary>
    public const string DifferenceKind = "Differs from the source (kept)";

    private static string Show(object v) => v switch { bool b => b ? "yes" : "no", string t => $"'{t}'", _ => v.ToString() ?? "" };

    public async Task<ImportReport> ImportAsync(ImportReference reference, CancellationToken ct = default)
    {
        var report = new ImportReport();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var groups = await UpsertCourseGroupsAsync(reference, report, ct);
        await AddPlanCoursesAsync(reference, groups, report, ct);
        report.Count("Clash groups", await new GeneratedClashGroups(db).RebuildAsync(ct));

        await tx.CommitAsync(ct);
        return report;
    }

    private async Task<Dictionary<string, CourseGroup>> UpsertCourseGroupsAsync(
        ImportReference reference, ImportReport report, CancellationToken ct)
    {
        var halls = await db.Halls.ToDictionaryAsync(h => h.Code, ct);
        var groups = CourseGroupLookup.ByLabel(await db.CourseGroups.Include(g => g.Codes).Include(g => g.FixedHalls).AsSplitQuery().ToListAsync(ct), reference);
        var removed = await RemovalRecords.LoadAsync(db, ct);
        var limits = await db.SectionLimits.AsNoTracking().SingleAsync(ct);

        foreach (var r in reference.CourseGroups)
        {
            if (!groups.TryGetValue(r.Label, out var g))
            {
                // A new course group gets every field from the reference file.
                g = new CourseGroup
                {
                    Label = r.Label, Title = r.Title, Pearson = r.Pearson,
                    SectionLimit = limits.For(r.Pearson),                       // D-20, FR-018
                    NeedsComputers = r.NeedsComputers,                          // D-19, D-40, HC-023
                    IsOnline = r.Online,                                        // D-07, HC-028
                    MeetingSlots = r.MeetingSlots,                              // D-39, HC-013
                    IsTimetabled = true,                                        // non-timetabled items are not in the file (D-08)
                };
                db.CourseGroups.Add(g);
                groups[r.Label] = g;
                report.Count("Course groups added");
            }
            else if (g.IsPlaceholder)
            {
                // HC-029, D-52: entered by the administrator as a course of another school; the import never turns it into an SCI course.
                report.Issue(DifferenceKind, $"{r.Label}: is entered as a placeholder of another school, the reference file has it as an SCI course (kept)", Source);
                continue;
            }
            else
            {
                // D-52: an existing course group keeps its values (they may be screen edits); differences are reported.
                report.Count("Course groups existing");
                void Differs(string field, object current, object file)
                {
                    if (!Equals(current, file))
                        report.Issue(DifferenceKind, $"{r.Label}: {field} is {Show(current)}, the reference file says {Show(file)} (kept)", Source);
                }
                Differs("label", g.Label, r.Label);   // added on a screen with another label, found by its code (D-83)
                Differs("title", g.Title, r.Title);
                Differs("Pearson level", g.Pearson, r.Pearson);
                Differs("needs computers", g.NeedsComputers, r.NeedsComputers);
                Differs("online", g.IsOnline, r.Online);
                Differs("meeting slots", g.MeetingSlots, r.MeetingSlots);
            }

            // Codes and fixed halls (HC-021, HC-022): add what is missing, keep and report the rest (D-52).
            foreach (var code in r.Codes.Distinct().Where(c => g.Codes.All(x => x.Code != c)))
            {
                if (g.Id != 0 && removed.Code(g.Id, code) is { } rc)
                {
                    report.Issue(RemovalRecords.SkippedKind, $"{r.Label}: code {code} skipped: {RemovalRecords.Describe(rc)}", Source);
                    continue;
                }
                g.Codes.Add(new CourseCode { Code = code });
                if (g.Id != 0) report.Count("Course codes added");
            }
            foreach (var extra in g.Codes.Where(c => !r.Codes.Contains(c.Code)))
                report.Issue(DifferenceKind, $"{r.Label}: code {extra.Code} is not in the reference file (kept)", Source);

            foreach (var code in r.FixedHalls)
            {
                if (!halls.TryGetValue(code, out var hall)) { report.Issue("Unknown hall", $"{r.Label}: fixed hall '{code}'", Source); continue; }
                if (g.FixedHalls.Any(h => h.Id == hall.Id)) continue;
                if (g.Id != 0 && removed.Hall(g.Id, hall.Id) is { } rh)
                {
                    report.Issue(RemovalRecords.SkippedKind, $"{r.Label}: fixed hall {code} skipped: {RemovalRecords.Describe(rh)}", Source);
                    continue;
                }
                g.FixedHalls.Add(hall);
                if (g.Id != 0) report.Count("Fixed halls added");
            }
            foreach (var extra in g.FixedHalls.Where(h => !r.FixedHalls.Contains(h.Code)))
                report.Issue(DifferenceKind, $"{r.Label}: fixed hall {extra.Code} is not in the reference file (kept)", Source);
        }

        await db.SaveChangesAsync(ct);
        return groups;
    }

    /// <summary>
    /// Adds the plan courses that are missing. A plan the administrator edited keeps its edits (D-52, D-83): existing rows
    /// stay, removed ones are not added back, and every difference is reported.
    /// </summary>
    private async Task AddPlanCoursesAsync(
        ImportReference reference, Dictionary<string, CourseGroup> groups, ImportReport report, CancellationToken ct)
    {
        // The file has one row per code; a plan course is one course group in one plan semester.
        var rows = new Dictionary<(PlanVersion, StudyProgram, string, int), PlanCourse>();
        foreach (var p in reference.PlanCourses)
        {
            if (!groups.TryGetValue(reference.CanonicalLabel(p.Label), out var g))
            {
                report.Issue("Unknown label", $"Plan course {p.Code} '{p.Label}'", Source);
                continue;
            }
            var plan = (PlanVersion)p.Plan;
            var key = (plan, p.Program, p.Semester, g.Id);
            if (rows.TryGetValue(key, out var existing))
            {
                existing.IsElective &= p.Elective;   // required in any code wins
                continue;
            }
            rows[key] = new PlanCourse
            {
                Plan = plan, Program = p.Program, YearLevel = p.YearLevel, Semester = p.Semester,
                IsElective = p.Elective, CourseGroupId = g.Id,
            };
        }

        var labels = groups.Values.Distinct().ToDictionary(g => g.Id, g => g.Label);
        var removed = await RemovalRecords.LoadAsync(db, ct);
        var stored = await db.PlanCourses.OrderBy(p => p.Id).ToListAsync(ct);
        string Place(PlanCourse p) => $"{labels.GetValueOrDefault(p.CourseGroupId)}: {RemovalRecords.PlanKey(p.Plan, p.Program, p.Semester)}";
        foreach (var (key, row) in rows)
        {
            if (stored.FirstOrDefault(p => (p.Plan, p.Program, p.Semester, p.CourseGroupId) == key) is { } same)
            {
                if (same.IsElective != row.IsElective)
                    report.Issue(DifferenceKind, $"{Place(same)} is {(same.IsElective ? "elective" : "required")}, the reference file says {(row.IsElective ? "elective" : "required")} (kept)", Source);
                if (same.YearLevel != row.YearLevel)
                    report.Issue(DifferenceKind, $"{Place(same)} is in year {same.YearLevel}, the reference file says year {row.YearLevel} (kept)", Source);
            }
            else if (removed.Plan(row.CourseGroupId, RemovalRecords.PlanKey(row.Plan, row.Program, row.Semester)) is { } r)
                report.Issue(RemovalRecords.SkippedKind, $"{Place(row)} skipped: {RemovalRecords.Describe(r)}", Source);
            else db.PlanCourses.Add(row);
        }
        foreach (var extra in stored.Where(p => !rows.ContainsKey((p.Plan, p.Program, p.Semester, p.CourseGroupId))))
            report.Issue(DifferenceKind, $"{Place(extra)} is not in the reference file (kept)", Source);
        await db.SaveChangesAsync(ct);
        report.Count("Plan courses", await db.PlanCourses.CountAsync(ct));
    }

    /// <summary>Generated clash-group name, e.g. "2022-CS-Y4" (same as the benchmark workbook).</summary>
    public static string ClashGroupName(PlanVersion plan, StudyProgram program, int yearLevel) =>
        $"{(int)plan}-{program}-Y{yearLevel}";
}
