using System.Net;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Tests.Import;
using Timetabling.Domain;
using Timetabling.Infrastructure.Export;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Import.Reference;
using Timetabling.Infrastructure.Import.Workbook;
using Timetabling.Solver.Evaluation;

namespace Timetabling.Api.Tests.Export;

/// <summary>Sheet Main of the export reads back with the importer's parser (FR-047, RPT-013). No database needed.</summary>
public class TimetableWorkbookTests
{
    private static readonly ImportReference R = ImportReference.Load();

    private static readonly (TimeOnly, TimeOnly)[] Slots =
        [.. Enumerable.Range(0, 6).Select(i => (new TimeOnly(8, 30).AddMinutes(90 * i), new TimeOnly(10, 0).AddMinutes(90 * i)))];

    private static ExportRow Row(int id, string label, int section, string pattern, int slot, string? hall, string? instructor, int length = 1) =>
        new(id, label, $"{label} title", "", section, pattern, slot, length, hall, instructor, null, false, false, false, null);

    private static ExportData Data(params ExportRow[] rows) => new(
        "Sample term", "Sample data", VersionOrigin.Manual, VersionStatus.Draft, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
        Slots, ["SUN/WED", "MON/THU", "SAT/TUE"], ["S-207", "S-208"], rows, [],
        new ExportEvaluation("Default", new EvaluationResult([], [], [], []), new Dictionary<int, string>(),
            new Dictionary<int, string>(), new Dictionary<int, string>()));

    private static List<MainCell> ReadBack(ExportData data, Func<string, int?> meetingSlots)
    {
        using var wb = new XLWorkbook(new MemoryStream(TimetableWorkbook.ToBytes(data)));
        var report = new ImportReport();
        return MainSheet.ApplyDuplicateRule(MainSheet.Read(wb.Worksheet("Main"), R, report), meetingSlots, report);
    }

    [Fact]
    public void Same_hall_and_slot_no_hall_and_blocks_all_read_back()
    {
        var data = Data(
            Row(1, "Sample A", 1, "SUN/WED", 1, "S-207", "Sample Instructor"),
            Row(2, "Sample B", 2, "SUN/WED", 1, "S-207", null),               // HC-002 breach: second row for S-207
            Row(3, "Sample C", 1, "MON/THU", 3, null, null),                  // online, HC-028
            Row(4, "Sample D", 1, "SAT/TUE", 4, "S-208", "Sample Instructor", length: 2));   // 3-hour block, D-39

        var cells = ReadBack(data, l => l == "Sample D" ? 2 : 1);

        Assert.Equal(4, cells.Count);
        Assert.Equal(["S-207", "S-207"], cells.Where(c => c.Pattern == "SUN/WED").Select(c => c.Hall));
        Assert.Equal("Sample Instructor", cells.Single(c => c.Label == "Sample A").Instructor);
        Assert.Null(cells.Single(c => c.Label == "Sample B").Instructor);
        Assert.Equal(TimetableWorkbook.NoHall, cells.Single(c => c.Label == "Sample C").Hall);
        var block = cells.Single(c => c.Label == "Sample D");
        Assert.Equal((4, 2, "SAT/TUE"), (block.Slot, block.Length, block.Pattern));
    }

    [Fact]
    public void Labels_the_workbook_and_names_the_file()
    {
        var data = Data(Row(1, "Sample A", 1, "SUN/WED", 1, "S-207", null));
        using var wb = TimetableWorkbook.Build(data);
        Assert.Equal(["Main", "Sections", "Instructors", "Programs", "Evaluation"], wb.Worksheets.Select(w => w.Name));
        foreach (var name in new[] { "Sections", "Instructors", "Programs", "Evaluation" })
        {
            var ws = wb.Worksheet(name);
            Assert.Equal("Term: Sample term", ws.Cell(2, 1).GetText());
            Assert.Equal("Version: Sample data", ws.Cell(3, 1).GetText());
            Assert.StartsWith("Origin: Manual", ws.Cell(4, 1).GetText());
            Assert.Equal("Exported: 1970-01-01 02:00 (Jordan time)", ws.Cell(5, 1).GetText());
        }
        Assert.Equal("Sample term Sample data 1970-01-01 0200.xlsx", TimetableWorkbook.FileName(data with { TermName = "Sample term" }));
        Assert.Equal("Fall 2026-27 v1 1970-01-01 0200.xlsx", TimetableWorkbook.FileName(data with { TermName = "Fall 2026/27", VersionName = "v1" }));
    }
}

/// <summary>Export of the imported Fall 2026/27 draft (FR-047, RPT-013, D-43) and the export endpoint.</summary>
[Collection(DatabaseCollection.Name)]
public class TimetableExportTests(TestDatabase database)
{
    private static readonly ImportReference R = ImportReference.Load();

    private async Task<Guid> ImportedFall2026Async()
    {
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!;
        await new SourceDataImporter(database.CreateContext).ImportAsync(dir);
        await using var db = database.CreateContext();
        var term = await db.Terms.SingleAsync(t => t.Name == "Fall 2026/27");
        return (await db.TimetableVersions.SingleAsync(v => v.TermId == term.Id && v.Origin == VersionOrigin.Import)).Id;
    }

    [DbFact]
    public async Task Main_sheet_round_trips_through_the_importer_parser()
    {
        var versionId = await ImportedFall2026Async();
        await using var db = database.CreateContext();

        var file = await new TimetableExporter(db).ExportAsync(versionId, DateTimeOffset.UtcNow);
        Assert.NotNull(file);

        // What the database holds for the version.
        var expected = await db.Assignments.AsNoTracking().Where(a => a.VersionId == versionId)
            .Join(db.Offerings, a => a.Section!.OfferingId, o => o.Id, (a, o) => new
            {
                o.CourseGroup!.Label, a.Section!.Number, Pattern = db.DayPatterns.Single(p => p.Id == a.DayPatternId).Code,
                a.StartSlot, o.CourseGroup.MeetingSlots,
                Hall = db.Halls.Where(h => h.Id == a.HallId).Select(h => h.Code).SingleOrDefault(),
                Instructor = db.Instructors.Where(i => i.Id == a.InstructorId).Select(i => i.Name).SingleOrDefault(),
            })
            .ToListAsync();
        Assert.Equal(149, expected.Count);

        // What the importer's parser reads back from sheet Main.
        using var wb = new XLWorkbook(new MemoryStream(file.Content));
        var meeting = await db.CourseGroups.ToDictionaryAsync(g => g.Label, g => (int?)g.MeetingSlots);
        var report = new ImportReport();
        var cells = MainSheet.ApplyDuplicateRule(MainSheet.Read(wb.Worksheet("Main"), R, report), meeting.GetValueOrDefault, report);

        Assert.Equal(149, cells.Count);
        Assert.DoesNotContain(cells, c => c.RenumberedFrom is not null);
        Assert.Equal(2, cells.Count(c => c.Length == 2));                              // D-39 blocks
        Assert.Equal(31, cells.Count(c => c.Instructor is null));                      // A5
        Assert.DoesNotContain(report.Issues, i => i.Kind == "Unknown slot");
        Assert.Equal(
            expected.Select(e => (e.Label, e.Number, e.Pattern, e.StartSlot, e.MeetingSlots, e.Hall, e.Instructor)).Order().ToList(),
            cells.Select(c => (c.Label, c.Section, c.Pattern, c.Slot, c.Length, (string?)c.Hall, c.Instructor)).Order().ToList());

        // The other sheets: one row per section, and the evaluator's verdict as in the evaluation endpoint.
        var sections = wb.Worksheet("Sections");
        Assert.Equal(149, sections.RangeUsed()!.LastRow().RowNumber() - 7);           // 5 label rows, blank, header
        Assert.Equal("Term: Fall 2026/27", sections.Cell(2, 1).GetText());
        Assert.StartsWith("Origin: Import", sections.Cell(4, 1).GetText());
        var evaluation = wb.Worksheet("Evaluation");
        var texts = evaluation.CellsUsed().Select(c => c.Value.IsText ? c.Value.GetText() : "").ToHashSet();
        Assert.Contains("HC-022", texts);
        Assert.Contains("HC-024", texts);
        Assert.Contains("SC-002", texts);
        var unassigned = evaluation.CellsUsed().Single(c => c.Value.IsText && c.GetText() == "Unassigned sections" && c.Address.ColumnNumber == 1
                                                           && c.Style.Font.FontSize > 11);
        Assert.Equal(31, evaluation.Column(1).CellsUsed().Count(c => c.Address.RowNumber > unassigned.Address.RowNumber + 1));
        Assert.Contains(wb.Worksheet("Instructors").CellsUsed(), c => c.Value.IsText && c.GetText() == TimetableWorkbook.Unassigned);
        Assert.True(wb.Worksheet("Programs").RangeUsed()!.LastRow().RowNumber() > 7);
    }

    [DbFact]
    public async Task Export_endpoint_returns_the_workbook()
    {
        var versionId = await ImportedFall2026Async();
        // Environment variables override user-secrets, so the API uses the test database.
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        using var client = new TestApiFactory().CreateClient();

        using var response = await client.GetAsync($"/api/versions/{versionId}/export.xlsx");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ExportedFile.ContentType, response.Content.Headers.ContentType?.MediaType);
        var fileName = response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName;
        Assert.NotNull(fileName);
        Assert.StartsWith("Fall 2026-27 Imported from Fall2027-2026-2.xlsx ", fileName.Trim('"'));
        Assert.EndsWith(".xlsx", fileName.Trim('"'));

        using var wb = new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        Assert.Equal(["Main", "Sections", "Instructors", "Programs", "Evaluation"], wb.Worksheets.Select(w => w.Name));

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/versions/{Guid.NewGuid()}/export.xlsx")).StatusCode);
    }
}
