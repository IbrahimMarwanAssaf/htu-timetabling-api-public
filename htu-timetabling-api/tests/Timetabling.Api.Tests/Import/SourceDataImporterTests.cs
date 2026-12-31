using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Infrastructure.Import;

namespace Timetabling.Api.Tests.Import;

/// <summary>
/// The whole SourceData import re-creates the Fall 2026/27 benchmark input (D-35, §19.1): 149 sections,
/// 43 course groups, 37 instructors, 36 preferences; eligibility 203 ticked + 95 taught before + 6 allowed
/// (D-41, D-48) = 222 distinct pairs (numbers from Benchmark/_build/build_benchmark.py).
/// </summary>
[Collection(DatabaseCollection.Name)]
public class SourceDataImporterTests(TestDatabase database)
{
    [DbFact]
    public async Task Recreates_the_benchmark_input()
    {
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!;
        var importer = new SourceDataImporter(database.CreateContext);
        await importer.ImportAsync(dir);
        var report = await importer.ImportAsync(dir);   // repeatable

        Assert.DoesNotContain(report.Issues, i => i.Kind is "Response not matched" or "Unknown course title" or "Unknown label"
                                                  or "Instructor without rank" or "Unclear answer" or "Unknown slot");
        Assert.Equal(36, report.Counts["Preferences"]);
        Assert.Equal(203, report.Counts["Ticked courses"]);
        Assert.Equal(95, report.Counts["Taught before"]);
        Assert.Equal(6, report.Counts["Allowed by administrator"]);

        await using var db = database.CreateContext();
        var term = await db.Terms.SingleAsync(t => t.Name == "Fall 2026/27");
        Assert.Equal(37, await db.Instructors.CountAsync());
        Assert.Equal(149, await db.Sections.CountAsync(s => db.Offerings.Any(o => o.Id == s.OfferingId && o.TermId == term.Id)));
        Assert.Equal(43, await db.Offerings.CountAsync(o => o.TermId == term.Id));
        Assert.Equal(36, await db.InstructorPreferences.CountAsync(p => p.TermId == term.Id));
        Assert.Equal(115, (await db.InstructorPreferences.Where(p => p.TermId == term.Id).ToListAsync()).Sum(p => p.PreferredSlots.Count));
        Assert.Equal(222, await db.Eligibilities.Where(e => e.TermId == term.Id)
            .Select(e => new { e.InstructorId, e.CourseGroupId }).Distinct().CountAsync());

        // D-12: Fall 2026/27 uses the 2026 plan for year 1 and the 2022 plan for years 2–4.
        var active = (await db.ClashGroups.ToListAsync()).Where(c => ClashGroupSelection.IsActive(c, term)).Select(c => c.Name).Order();
        Assert.Equal(["2022-CS-Y2", "2022-CS-Y3", "2022-CS-Y4", "2022-CYS-Y2", "2022-CYS-Y3", "2022-CYS-Y4",
                      "2022-DSAI-Y2", "2022-DSAI-Y3", "2022-DSAI-Y4", "2026-CS-Y1", "2026-CYS-Y1", "2026-DSAI-Y1"], active);
    }
}
