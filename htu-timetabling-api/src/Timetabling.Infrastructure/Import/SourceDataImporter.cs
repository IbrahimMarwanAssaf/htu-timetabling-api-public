using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import.Form;
using Timetabling.Infrastructure.Import.Reference;
using Timetabling.Infrastructure.Import.Workbook;

namespace Timetabling.Infrastructure.Import;

/// <summary>
/// Imports the repository's <c>SourceData/</c> folder in the order the steps depend on each other (FR-020),
/// re-creating the Fall 2026/27 benchmark input (D-35, spec §19.1):
/// <list type="number">
/// <item>reference data (course groups, plans, clash groups);</item>
/// <item>the Fall 2026/27 draft as the planned term (instructors with ranks, offering, sections, manual timetable);</item>
/// <item>the instructor form (preferences, ticked courses);</item>
/// <item>Fall 2025/26 and Summer 2026 as history, then "taught before" and admin-allowed eligibility (D-23).</item>
/// </list>
/// Every step can run again; the result is the same.
/// </summary>
public sealed class SourceDataImporter(Func<TimetablingDbContext> createContext)
{
    public static readonly TermFile PlannedTerm = new("Fall 2026/27", TermKind.Fall, 2026, "Workbooks/Fall2027-2026-2.xlsx");
    public static readonly TermFile[] HistoryTerms =
    [
        new("Fall 2025/26", TermKind.Fall, 2025, "Workbooks/Fall2025-2026-4.xlsx"),
        new("Summer 2025/26", TermKind.Summer, 2025, SummerFile),   // summer at the end of 2025/26 (D-38)
    ];
    /// <summary>The Summer 2026 workbook, which gives the starting value of the Summer availability (D-56).</summary>
    public const string SummerFile = "Workbooks/Summer2026-2.xlsx";
    public const string FormFile = "Fall 2027 Inst (Responses).xlsx";

    public sealed record TermFile(string Name, TermKind Kind, int AcademicYearStart, string RelativePath);

    public async Task<ImportReport> ImportAsync(string sourceDataDir, CancellationToken ct = default)
    {
        var reference = ImportReference.Load();
        var report = new ImportReport();

        await using (var db = createContext()) report.Merge(await new ReferenceImporter(db).ImportAsync(reference, ct));

        var plannedPath = Path.Combine(sourceDataDir, PlannedTerm.RelativePath);
        Term planned;
        await using (var db = createContext())
        {
            planned = await GetOrNewTermAsync(db, PlannedTerm, ct);
            // D-52: re-import never overwrites screen edits. Once the planned term has an offering (sections, planning sizes,
            // seats may have been edited) or any version, its workbook is not imported again.
            // Placeholders entered first (FR-056) don't count: they are not in the workbook, and its import keeps them.
            if (planned.Id != 0 && (await db.Offerings.AnyAsync(o => o.TermId == planned.Id && !o.CourseGroup!.IsPlaceholder, ct)
                                    || await db.TimetableVersions.AnyAsync(v => v.TermId == planned.Id, ct)))
                report.Issue("Planned term kept", $"{planned.Name} already has an offering; its workbook was not imported again (D-52)",
                    PlannedTerm.RelativePath);
            else
                report.Merge(await new WorkbookImporter(db, reference).ImportAsync(planned, plannedPath, WorkbookRole.CurrentTerm, ct));
        }

        await using (var db = createContext())
        {
            var ranks = RankSheet.ReadFile(plannedPath, reference, new ImportReport());   // issues already reported above
            report.Merge(await new FormImporter(db, reference).ImportAsync(planned, Path.Combine(sourceDataDir, FormFile), ranks, ct));
        }

        foreach (var h in HistoryTerms)
        {
            await using var db = createContext();
            var term = await GetOrNewTermAsync(db, h, ct);
            var r = await new WorkbookImporter(db, reference).ImportAsync(term, Path.Combine(sourceDataDir, h.RelativePath), WorkbookRole.History, ct);
            report.Merge(Prefixed(r, h.Name));
        }

        await using (var db = createContext())
        {
            var builder = new EligibilityBuilder(db);
            report.Merge(await builder.RebuildTaughtBeforeAsync(planned, ct));
            report.Merge(await builder.ImportAllowedByAdminAsync(planned, reference, ct));
        }

        // D-56: after the steps that add instructors, so every instructor gets a starting value.
        await using (var db = createContext())
            report.Merge(await new SummerAvailabilityImporter(db, reference).ImportAsync(Path.Combine(sourceDataDir, SummerFile), ct));
        return report;
    }

    private static async Task<Term> GetOrNewTermAsync(TimetablingDbContext db, TermFile t, CancellationToken ct) =>
        await db.Terms.SingleOrDefaultAsync(x => x.Name == t.Name, ct)
        ?? new Term { Name = t.Name, Kind = t.Kind, AcademicYearStart = t.AcademicYearStart };

    /// <summary>History counts are kept apart from the planned term's counts.</summary>
    private static ImportReport Prefixed(ImportReport r, string term)
    {
        var p = new ImportReport();
        foreach (var i in r.Issues) p.Issue(i.Kind, i.Item, i.Source);
        foreach (var (k, v) in r.Counts) p.Count($"{term}: {k}", v);
        return p;
    }
}
