using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import.Reference;
using Timetabling.Infrastructure.Import.Workbook;

namespace Timetabling.Infrastructure.Import;

/// <summary>
/// Starting value of the Summer availability (D-56, D-22, FR-051): available if the instructor has at least one
/// section in the Summer 2026 timetable (sheet <c>Main</c>), otherwise not. The names in the drop-down list (sheet
/// <c>Data</c>) don't count. Names are matched through the existing aliases; unmatched names are reported, never
/// guessed. A value the administrator set on the screen is never overwritten (D-52).
/// </summary>
public sealed class SummerAvailabilityImporter(TimetablingDbContext db, ImportReference reference)
{
    public const string UnmatchedKind = "Summer availability: name not matched";

    public async Task<ImportReport> ImportAsync(string path, CancellationToken ct = default)
    {
        var report = new ImportReport();
        List<MainCell> cells;
        await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var wb = new XLWorkbook(stream))
            cells = MainSheet.Read(wb.Worksheet("Main"), reference, new ImportReport());   // its issues are reported by the workbook import

        var instructors = await db.Instructors.Include(i => i.Aliases).ToListAsync(ct);
        var byName = instructors.ToDictionary(i => i.Name, i => i.Id);
        foreach (var i in instructors)
            foreach (var a in i.Aliases) byName.TryAdd(a.Alias, i.Id);

        var present = new HashSet<int>();
        foreach (var byInstructor in cells.Where(c => c.Instructor is not null).GroupBy(c => c.Instructor!))
        {
            if (byName.TryGetValue(byInstructor.Key, out var id)) present.Add(id);
            else report.Issue(UnmatchedKind, $"'{byInstructor.Key}'", $"{Path.GetFileName(path)} Main!{byInstructor.First().Address}");
        }

        foreach (var i in instructors.Where(i => i.SummerAvailabilitySource != SummerAvailabilitySource.SetByAdmin))
        {
            i.AvailableInSummer = present.Contains(i.Id);
            i.SummerAvailabilitySource = SummerAvailabilitySource.Summer2026Workbook;
        }
        await db.SaveChangesAsync(ct);
        report.Count("Available in Summer", instructors.Count(i => i.AvailableInSummer));
        return report;
    }
}
