using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Import.Reference;
using Timetabling.Infrastructure.Import.Workbook;

namespace Timetabling.Api.Tests.Import;

/// <summary>
/// D-52, D-83: the import finds a course or hall that was added on a screen instead of adding it twice, and a section that was
/// deactivated stays inactive when its workbook is imported again.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class ImportFindsScreenDataTests(TestDatabase database)
{
    private static readonly ImportReference R = ImportReference.Load();

    private async Task<ImportReport> ImportFall2025Async()
    {
        await using var db = database.CreateContext();
        var term = await db.Terms.SingleOrDefaultAsync(t => t.Name == "Fall 2025/26") ?? new Term { Name = "Fall 2025/26", Kind = TermKind.Fall, AcademicYearStart = 2025 };
        return await new WorkbookImporter(db, R).ImportAsync(term, SourceData.Workbook(SourceData.Fall2025), WorkbookRole.History);
    }

    [DbFact]
    public async Task Courses_halls_and_inactive_sections_survive_an_import()
    {
        await database.ResetAsync();
        try
        {
            var db1 = R.CourseGroups.Single(g => g.Label == "DB");
            await using (var db = database.CreateContext())
            {
                db.CourseGroups.AddRange(
                    new CourseGroup { Label = "foc", Title = "Sample title", SectionLimit = 24, Codes = [new() { Code = "X1" }] },           // same label, other case
                    new CourseGroup { Label = "Databases", Title = "Sample title 2", SectionLimit = 24, Codes = [new() { Code = db1.Codes[0] }] });   // same code
                await db.SaveChangesAsync();
                await db.Halls.Where(h => h.Code == "S-207").ExecuteDeleteAsync();   // a hall the workbook uses and the database lacks
            }
            ImportReport reference;
            await using (var db = database.CreateContext()) reference = await new ReferenceImporter(db).ImportAsync(R);
            await using (var db = database.CreateContext())
            {
                Assert.Equal(R.CourseGroups.Count, await db.CourseGroups.CountAsync());
                Assert.False(await db.CourseGroups.AnyAsync(g => g.Label == "FoC" || g.Label == "DB"));
                Assert.Equal("Sample title", (await db.CourseGroups.SingleAsync(g => g.Label == "foc")).Title);   // kept (D-52)
                Assert.True(await db.ClashGroups.AnyAsync(c => c.Courses.Any(g => g.Label == "Databases")));       // from the plans now
                Assert.Contains(reference.Issues, i => i.Kind == ReferenceImporter.DifferenceKind && i.Item.StartsWith("DB: label is 'Databases'"));
            }

            var first = await ImportFall2025Async();
            Assert.DoesNotContain(first.Issues, i => i.Kind == "Unknown label" && (i.Item.Contains("FoC") || i.Item.Contains("DB")));
            const string unknown = "S-207";   // now added on the screen, with that name as an alias (D-18)
            Assert.Contains(first.Issues, i => i.Kind == "Hall not in the SCI list (D-18)" && i.Item.Contains($"'{unknown}'"));
            int halls, course, number;
            await using (var db = database.CreateContext())
            {
                Assert.True(await db.Offerings.AnyAsync(o => o.CourseGroup!.Label == "foc" && o.Sections.Count > 0));
                Assert.True(await db.Offerings.AnyAsync(o => o.CourseGroup!.Label == "Databases" && o.Sections.Count > 0));
                db.Halls.Add(new Hall { Code = "T-900", Capacity = 30, Aliases = [new() { Alias = unknown.ToLowerInvariant() }] });
                var section = await db.Offerings.Where(o => o.CourseGroup!.Label == "foc").SelectMany(o => o.Sections).OrderBy(s => s.Number).LastAsync();
                section.IsActive = false;
                await db.SaveChangesAsync();
                (halls, course, number) = (await db.Halls.CountAsync(), (await db.Offerings.SingleAsync(o => o.Id == section.OfferingId)).CourseGroupId, section.Number);
            }

            var again = await ImportFall2025Async();
            Assert.DoesNotContain(again.Issues, i => i.Kind == "Hall not in the SCI list (D-18)" && i.Item.Contains($"'{unknown}'"));
            Assert.Contains(again.Issues, i => i.Kind == "Section kept inactive" && i.Item.StartsWith($"foc {number}:"));
            Assert.Equal(first.Counts["Sections"], again.Counts["Sections"]);
            // The upload screen reads the same workbook (FR-061): two labels of the file may be one course here.
            await using (var db = database.CreateContext())
            {
                using var wb = new ClosedXML.Excel.XLWorkbook(SourceData.Workbook(SourceData.Fall2025));
                var term = await db.Terms.SingleAsync(t => t.Name == "Fall 2025/26");
                await new WorkbookImporter(db, R).ImportAsync(term, wb, "sample.xlsx", WorkbookRole.History, addOnly: true);
            }
            await using (var db = database.CreateContext())
            {
                Assert.Equal(halls, await db.Halls.CountAsync());
                Assert.True(await db.Assignments.AnyAsync(a => a.HallId == db.Halls.Single(h => h.Code == "T-900").Id));
                var inactive = Assert.Single(await db.Sections.Where(s => !s.IsActive).ToListAsync());
                Assert.Equal((course, number), ((await db.Offerings.SingleAsync(o => o.Id == inactive.OfferingId)).CourseGroupId, inactive.Number));
            }
        }
        finally
        {
            await database.ResetAsync();
        }
    }
}
