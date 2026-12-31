using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml.Linq;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Export;
using Timetabling.Infrastructure.Identity;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Timetabling.Api.Tests.Export;

/// <summary>The text of a PDF: its title and other properties, bookmarks and the pages.</summary>
internal static class PdfText
{
    public static string Read(byte[] file)
    {
        using var pdf = PdfDocument.Open(file);
        var i = pdf.Information;
        var text = new StringBuilder().AppendLine(string.Join("\n", i.Title, i.Author, i.Subject, i.Keywords, i.Creator, i.Producer));
        if (pdf.TryGetBookmarks(out var bookmarks)) foreach (var b in bookmarks.GetNodes()) text.AppendLine(b.Title);
        foreach (var page in pdf.GetPages()) text.AppendLine(ContentOrderTextExtractor.GetText(page));
        return text.ToString();
    }
}

/// <summary>What a person can read in a workbook: its properties, sheet names, defined names and all cell texts, without the style markup.</summary>
internal static class WorkbookText
{
    public static string Read(byte[] file)
    {
        var text = new StringBuilder();
        using var zip = new ZipArchive(new MemoryStream(file));
        foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.Ordinal)))
        {
            using var stream = entry.Open();
            var root = XDocument.Load(stream).Root!;
            foreach (var node in root.DescendantNodes().OfType<XText>()) text.AppendLine(node.Value);
            foreach (var name in root.DescendantsAndSelf().Attributes("name")) text.AppendLine(name.Value);
        }
        return text.ToString();
    }
}

/// <summary>The PDF writer and the reduced rows on hand-built data (FR-047, RPT-013, D-57, D-83). No database needed.</summary>
public class PdfExportTests
{
    private static readonly (TimeOnly, TimeOnly)[] Slots =
        [.. Enumerable.Range(0, 6).Select(i => (new TimeOnly(8, 30).AddMinutes(90 * i), new TimeOnly(10, 0).AddMinutes(90 * i)))];

    private static ExportRow Row(int id, string label, int section, string pattern, int slot, string? hall, string? instructor, int length = 1) =>
        new(id, label, $"{label} title", "0101", section, pattern, slot, length, hall, instructor, Rank.Professor, true, true, true, "Sample.xlsx Main!C3");

    private static readonly ExportRow[] Rows =
    [
        Row(1, "Sample A", 1, "SUN/WED", 1, "S-207", "Sample Instructor"),
        Row(2, "Sample B", 2, "SUN/WED", 1, "S-207", null),                                       // HC-002 breach: both must show
        Row(3, "Sample C", 1, "MON/THU", 3, null, "Sample Instructor") with { IsOnline = true },  // HC-028
        Row(4, "Sample D", 1, "SAT/TUE", 4, "S-208", "Sample Instructor", length: 2),             // 3-hour block, D-39
        Row(5, "Sample E", 1, "MON/THU", 2, null, null) with { IsPlaceholder = true },            // other school, no SCI hall (HC-029)
        Row(6, "Sample Camp", 1, "SUN/WED+TUE", 1, "S-208", null, length: 2) with
        {
            IsPlaceholder = true, Session = new ExportSession("TUE", 5, [new ExportBlock("SUN/WED", null)], "SAT/TUE"),   // HC-027
        },
        Row(7, "Sample F", 1, "MON/THU", 4, null, "Another Instructor"),
    ];

    private static ExportData Data(params ExportRow[] rows) => new(
        "Sample term", "Secret version", VersionOrigin.Manual, VersionStatus.Draft, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
        Slots, ["SUN/WED", "MON/THU", "SAT/TUE"], ["S-207", "S-208"], rows,
        rows.Select(r => new ExportProgramRow("2026-CS-Y1", StudyProgram.CS, PlanVersion.Plan2026, 1, r.SectionId)).ToList(), null);

    [Fact]
    public void The_full_PDF_has_the_three_views_on_A4_landscape()
    {
        var file = TimetablePdf.ToBytes(Data(Rows));
        using (var pdf = PdfDocument.Open(file))
        {
            Assert.All(pdf.GetPages(), p => Assert.Equal((842, 595), ((int)Math.Round(p.Width), (int)Math.Round(p.Height))));
            Assert.Equal(5, pdf.NumberOfPages);   // three hall grids, instructors, programs
            string Page(int n) => ContentOrderTextExtractor.GetText(pdf.GetPage(n));
            foreach (var text in new[] { "Sample A 1", "Sample B 2", "Sample Camp 1", TimetableWorkbook.Unassigned, TimetableWorkbook.OtherSchool }) Assert.Contains(text, Page(1));
            Assert.Contains(TimetableWorkbook.NoHall, Page(2));
            Assert.DoesNotContain("Sample E", Page(2));                        // uses none of SCI's halls (HC-029)
            Assert.Contains("Sample Camp 1 (TUE)", Page(3));
            Assert.DoesNotContain("Sample E", Page(4));                        // no SCI instructor
            Assert.Contains("10:00-11:30", Page(5));
            Assert.Contains("08:30-11:30, TUE 14:30-16:00", Page(5));          // Bootcamp block and session
            Assert.Contains("Page 5 of 5", Page(5));
        }
        var all = PdfText.Read(file);
        Assert.Contains("Version: Secret version", all);                        // the administrator and the Dean see which version it is
        Assert.Contains("Halls, SUN/WED", all);                                 // bookmark
        Assert.DoesNotContain("Professor", all);
        Assert.EndsWith("Secret version 1970-01-01 0200.pdf", TimetablePdf.FileName(Data(Rows)));
    }

    [Fact]
    public void Long_lists_and_full_grids_continue_on_new_pages_and_lose_nothing()
    {
        var rows = Enumerable.Range(1, 200).Select(i => Row(i, $"Course{i:000}", i, "SUN/WED", 1 + i % 6, i % 2 == 0 ? "S-207" : null, $"Teacher{i % 9} WithAVeryLongNameWithoutAnySpace{i:000}")).ToArray();
        var text = PdfText.Read(TimetablePdf.ToBytes(Data(rows)));
        // Once in the hall view ("Course007 7"), and with its title once in the instructor and once in the program view.
        foreach (var r in rows)
        {
            Assert.True(text.Split($"{r.Label} {r.Section}").Length > 1, r.Label);
            Assert.Equal(2, text.Split($"{r.Label} title").Length - 1);
        }
        Assert.Contains("(continued)", text);
    }

    /// <summary>D-57, D-77, D-83: six columns, and a sensible text for online, other-school and unassigned sections.</summary>
    [Fact]
    public void The_reduced_rows_hold_course_section_days_time_hall_and_instructor_only()
    {
        Assert.Equal(["Course", "Section", "Days", "Time", "Hall", "Instructor"], typeof(PublishedRow).GetProperties().Select(p => p.Name));
        var t = PublishedTimetable.From(Data(Rows));
        Assert.Equal(
        [
            new("Sample A - Sample A title", 1, "SUN/WED", "08:30-10:00", "S-207", "Sample Instructor"),
            new("Sample B - Sample B title", 2, "SUN/WED", "08:30-10:00", "S-207", TimetableWorkbook.Unassigned),
            new("Sample C - Sample C title", 1, "MON/THU", "11:30-13:00", PublishedTimetable.Online, "Sample Instructor"),
            new("Sample Camp - Sample Camp title", 1, "SUN/WED+TUE", "08:30-11:30, TUE 14:30-16:00", "S-208", TimetableWorkbook.OtherSchool),
            new("Sample D - Sample D title", 1, "SAT/TUE", "13:00-16:00", "S-208", "Sample Instructor"),
            new("Sample E - Sample E title", 1, "MON/THU", "10:00-11:30", TimetableWorkbook.OtherSchool, TimetableWorkbook.OtherSchool),
            new PublishedRow("Sample F - Sample F title", 1, "MON/THU", "13:00-14:30", TimetableWorkbook.NoHall, "Another Instructor"),
        ], t.Rows);
        Assert.Equal("Sample term timetable 1970-01-01 0200.pdf", t.FileName("pdf"));
        Assert.Equal("Sample term my timetable 1970-01-01 0200.xlsx", PublishedTimetable.From(Data(Rows), new HashSet<int> { 1 }).FileName("xlsx"));
    }

    [Fact]
    public void A_timetable_without_sections_says_so()
    {
        var t = PublishedTimetable.From(Data(Rows), new HashSet<int>());
        Assert.Contains(PublishedTimetable.NoSections, PdfText.Read(TimetablePdf.ToBytes(t)));
        using var wb = new XLWorkbook(new MemoryStream(PublishedWorkbook.ToBytes(t)));
        Assert.Equal(PublishedTimetable.NoSections, wb.Worksheet(1).Cell(5, 1).GetText());
        Assert.Contains(PublishedTimetable.NoSections, PdfText.Read(TimetablePdf.ToBytes(Data())));
    }

    /// <summary>Several people may download at the same time.</summary>
    [Fact]
    public void Files_can_be_written_at_the_same_time() =>
        Parallel.For(0, 16, _ => Assert.Contains("Sample A 1", PdfText.Read(TimetablePdf.ToBytes(Data(Rows)))));

    /// <summary>Arabic letters are joined and drawn from right to left; numbers and Latin text keep their order.</summary>
    [Theory]
    [InlineData("Sample 3 (TUE)", "Sample 3 (TUE)")]
    [InlineData("محمد", "\uFEAA\uFEE4\uFEA4\uFEE3")]
    [InlineData("علاء", "\uFE80\uFEFC\uFECB")]                    // lam-alef is one letter; hamza stands alone
    [InlineData("دار", "\uFEAD\uFE8D\uFEA9")]                     // letters that never join the next one
    [InlineData("مُحَمَّد", "\uFEAA\uFEE4\uFEA4\uFEE3")]               // vowel marks are left out
    [InlineData("قاعة 12", "12 \uFE94\uFECB\uFE8E\uFED7")]
    [InlineData("Lab قاعة", "Lab \uFE94\uFECB\uFE8E\uFED7")]
    [InlineData("دار (دار)", "(\uFEAD\uFE8D\uFEA9) \uFEAD\uFE8D\uFEA9")]
    public void Arabic_is_joined_and_ordered_for_drawing(string text, string drawn) => Assert.Equal(drawn, ArabicText.ForDrawing(text));

    /// <summary>Every form of the table is the right letter, checked against Unicode itself.</summary>
    [Fact]
    public void Every_Arabic_letter_has_its_own_forms()
    {
        for (var c = '\u0621'; c <= '\u064A'; c++)
        {
            if (c is > '\u063A' and < '\u0641') continue;
            foreach (var text in new[] { $"{c}", $"ب{c}", $"{c}ب", $"ب{c}ب" })
            {
                var logical = new string(ArabicText.ForDrawing(text).Reverse().ToArray());
                Assert.All(logical, x => Assert.InRange(x, '\uFE80', '\uFEFC'));
                Assert.Equal(text, logical.Normalize(NormalizationForm.FormKC));
            }
        }
    }

    [Fact]
    public void An_Arabic_name_is_in_the_file_with_glyphs_of_the_embedded_font()
    {
        using var pdf = PdfDocument.Open(TimetablePdf.ToBytes(PublishedTimetable.From(Data(Row(1, "Sample A", 1, "SUN/WED", 1, "S-207", "محمد")))));
        var letters = pdf.GetPage(1).Letters;
        Assert.Contains(letters, l => l.Value == "\uFEAA");
        Assert.All(letters, l => Assert.Contains("DejaVu Sans Condensed", l.FontName));
    }
}

/// <summary>The PDF export and the reduced download through the API: rights and content (FR-047, D-51, D-57, D-77, D-83).</summary>
[Collection(DatabaseCollection.Name)]
public sealed class PublishedDownloadTests(TestDatabase database) : IAsyncLifetime
{
    private const string VersionName = "Secret CP-SAT seed 7";
    private static readonly string[] Formats = ["xlsx", "pdf"];
    private TestApiFactory? factory;
    private int termId, emptyTermId;
    private Guid publishedId, draftId, runId;

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(TestDatabase.ConnectionString)) return;
        await database.ResetAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        factory = new TestApiFactory();

        await using var db = database.CreateContext();
        var term = new Term { Name = "Sample term 2026/27", Kind = TermKind.Fall, AcademicYearStart = 2026 };
        var empty = new Term { Name = "Sample next term", Kind = TermKind.Spring, AcademicYearStart = 2026 };
        var course = new CourseGroup { Label = "SMP", Title = "Sample course", SectionLimit = 24 };
        var online = new CourseGroup { Label = "ONL", Title = "Sample online course", SectionLimit = 24, IsOnline = true };
        var other = new CourseGroup { Label = "OTH", Title = "Sample other school", SectionLimit = 24, IsPlaceholder = true };
        var mine = new Instructor { Name = "Sample Mine", Rank = Rank.AssistantProfessor };
        var colleague = new Instructor { Name = "Sample Colleague", Rank = Rank.AssistantProfessor };
        db.AddRange(term, empty, course, online, other, mine, colleague,
            new ClashGroup { Name = "2026-CS-Y1", Program = StudyProgram.CS, Plan = PlanVersion.Plan2026, YearLevel = 1, Courses = [course] });
        await db.SaveChangesAsync();
        (termId, emptyTermId) = (term.Id, empty.Id);
        db.Add(new InstructorPreference { InstructorId = mine.Id, TermId = term.Id, PreferredSlots = [1] });
        var sections = new List<Section>();
        foreach (var (group, count) in new[] { (course, 3), (online, 1), (other, 1) })
        {
            var offering = new Offering { TermId = term.Id, CourseGroupId = group.Id, Sections = [.. Enumerable.Range(1, count).Select(n => new Section { Number = n })] };
            db.Add(offering);
            sections.AddRange(offering.Sections);
        }
        var hall = await db.Halls.OrderBy(h => h.Id).FirstAsync();
        var run = new Run
        {
            Id = Guid.NewGuid(), TermId = term.Id, Engine = RunEngine.CpSat, TimeLimitSeconds = 600, Workers = 1, Seed = 1,
            Status = RunStatus.Completed, CreatedAt = DateTimeOffset.UtcNow, WallSeconds = 123.5,
        };
        db.Add(run);
        await db.SaveChangesAsync();
        runId = run.Id;

        TimetableVersion Version(string name, VersionStatus status, Guid? run) => new()
        {
            Id = Guid.NewGuid(), TermId = term.Id, Name = name, Status = status, Origin = VersionOrigin.Manual, CreatedAt = DateTimeOffset.UtcNow, RunId = run,
            Assignments =
            [
                new() { SectionId = sections[0].Id, DayPatternId = 1, StartSlot = 1, HallId = hall.Id, InstructorId = mine.Id, LockTime = true, LockHall = true, LockInstructor = true },
                new() { SectionId = sections[1].Id, DayPatternId = 2, StartSlot = 2, HallId = hall.Id, InstructorId = colleague.Id },
                new() { SectionId = sections[2].Id, DayPatternId = 3, StartSlot = 3, HallId = hall.Id },
                new() { SectionId = sections[3].Id, DayPatternId = 1, StartSlot = 4, InstructorId = mine.Id },
                new() { SectionId = sections[4].Id, DayPatternId = 2, StartSlot = 5 },
            ],
        };
        var published = Version(VersionName, VersionStatus.Published, run.Id);
        var draft = Version("Hidden draft", VersionStatus.Draft, null);
        db.AddRange(published, draft);
        // TestAuthHandler signs everyone in as the account "test-user"; here it belongs to an instructor.
        db.Users.Add(new AppUser { Id = "test-user", UserName = "test", CreatedAt = DateTimeOffset.UtcNow, InstructorId = mine.Id });
        await db.SaveChangesAsync();
        (publishedId, draftId) = (published.Id, draft.Id);
    }

    public async Task DisposeAsync()
    {
        if (factory is null) return;
        await factory.DisposeAsync();
        await database.ResetAsync();
    }

    private async Task<HttpResponseMessage> GetAsync(string role, string url)
    {
        var client = factory!.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, role);
        return await client.GetAsync(url);
    }

    private string Reduced(string format, bool mine = false, int? term = null) =>
        $"/api/terms/{term ?? termId}/published-timetable/export.{format}{(mine ? "?mine=true" : "")}";

    /// <summary>Everything that can be read in the file, with its name: the workbook's texts and names, or the PDF's text and properties.</summary>
    private static async Task<string> TextAsync(HttpResponseMessage response, string format)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(format == "pdf" ? ExportedFile.PdfContentType : ExportedFile.ContentType, response.Content.Headers.ContentType?.MediaType);
        var name = response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
        Assert.EndsWith("." + format, name);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        return name + "\n" + (format == "pdf" ? PdfText.Read(bytes) : WorkbookText.Read(bytes));
    }

    [DbTheory]
    [InlineData("Admin", HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Forbidden)]
    [InlineData("Dean", HttpStatusCode.OK, HttpStatusCode.NotFound, HttpStatusCode.OK, HttpStatusCode.Forbidden)]
    [InlineData("Instructor", HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.OK, HttpStatusCode.OK)]
    [InlineData("Student", HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.OK, HttpStatusCode.Forbidden)]
    [InlineData("none", HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized)]
    public async Task Downloads_by_role(string role, HttpStatusCode full, HttpStatusCode fullDraft, HttpStatusCode reduced, HttpStatusCode mine)
    {
        foreach (var format in Formats)
            foreach (var (url, expected) in new[]
                     {
                         ($"/api/versions/{publishedId}/export.{format}", full), ($"/api/versions/{draftId}/export.{format}", fullDraft),
                         (Reduced(format), reduced), (Reduced(format, mine: true), mine),
                         // Nothing published, and an unknown term: 404 for whoever may ask.
                         (Reduced(format, term: emptyTermId), reduced == HttpStatusCode.OK ? HttpStatusCode.NotFound : reduced),
                         (Reduced(format, term: 999999), reduced == HttpStatusCode.OK ? HttpStatusCode.NotFound : reduced),
                         (Reduced(format, mine: true, term: emptyTermId), mine == HttpStatusCode.OK ? HttpStatusCode.NotFound : mine),
                     })
            {
                using var response = await GetAsync(role, url);
                Assert.True(response.StatusCode == expected, $"{role} {url}: {response.StatusCode}, expected {expected}.");
                if (!response.IsSuccessStatusCode && role != "none" && url.Contains("mine")) Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            }
    }

    /// <summary>D-57, D-77: whoever downloads it, the reduced file shows the timetable and nothing about how it was made or rated.</summary>
    [DbTheory]
    [InlineData("Admin")]
    [InlineData("Dean")]
    [InlineData("Instructor")]
    [InlineData("Student")]
    public async Task The_reduced_files_hide_internal_data(string role)
    {
        foreach (var format in Formats)
            foreach (var mine in role == "Instructor" ? new[] { false, true } : [false])
            {
                var text = await TextAsync(await GetAsync(role, Reduced(format, mine)), format);
                foreach (var shown in new[] { "Course", "Section", "Days", "Time", "Hall", "Instructor", "SMP - Sample course", "SUN/WED", "08:30-10:00", "Sample Mine", "Online" })
                    Assert.Contains(shown, text);
                foreach (var hidden in new[] { VersionName, "CP-SAT", "seed", "Hidden draft", "Version:", "Origin", "Status", "Published", publishedId.ToString(), runId.ToString(), "123.5",
                             "Penalt", "Weight", "Violation", "HC-0", "SC-0", "Load", "taught", "Rank", "Professor", "Prefer", "Lock", "Slot", "Clash", "2026-CS-Y1" })
                    Assert.False(text.Contains(hidden, StringComparison.OrdinalIgnoreCase), $"{role} {format} mine={mine} shows '{hidden}'.");
                foreach (var others in new[] { "Sample Colleague", TimetableWorkbook.Unassigned, TimetableWorkbook.OtherSchool })
                    Assert.Equal(!mine, text.Contains(others));
            }
    }

    [DbFact]
    public async Task The_reduced_workbook_has_one_sheet_with_the_six_columns()
    {
        using var response = await GetAsync("Student", Reduced("xlsx"));
        using var wb = new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        var ws = Assert.Single(wb.Worksheets);
        Assert.Equal(PublishedTimetable.Columns, ws.Row(4).CellsUsed().Select(c => c.GetText()));
        Assert.Equal(6, ws.LastColumnUsed()!.ColumnNumber());
        Assert.Equal(["ONL - Sample online course 1", "OTH - Sample other school 1", "SMP - Sample course 1", "SMP - Sample course 2", "SMP - Sample course 3"],
            ws.RowsUsed().Where(r => r.RowNumber() > 4).Select(r => $"{r.Cell(1).GetText()} {r.Cell(2).GetDouble()}"));
        Assert.StartsWith("Sample term 2026-27 timetable ", response.Content.Headers.ContentDisposition?.FileNameStar);
    }

    /// <summary>The account decides whose sections these are; an account without an instructor gets none (403).</summary>
    [DbFact]
    public async Task My_sections_follow_the_signed_in_account()
    {
        await using (var db = database.CreateContext())
            await db.Users.ExecuteUpdateAsync(u => u.SetProperty(x => x.InstructorId, db.Instructors.Single(i => i.Name == "Sample Colleague").Id));
        foreach (var format in Formats)
        {
            var text = await TextAsync(await GetAsync("Instructor", Reduced(format, mine: true)), format);
            Assert.Contains("Sample Colleague", text);
            Assert.DoesNotContain("Sample Mine", text);
        }
        await using (var db = database.CreateContext()) await db.Users.ExecuteUpdateAsync(u => u.SetProperty(x => x.InstructorId, (int?)null));
        foreach (var format in Formats)
            Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync("Instructor", Reduced(format, mine: true))).StatusCode);
    }

    [DbFact]
    public async Task The_full_PDF_shows_the_views_and_the_version()
    {
        var text = await TextAsync(await GetAsync("Dean", $"/api/versions/{publishedId}/export.pdf"), "pdf");
        foreach (var shown in new[] { $"Version: {VersionName}", "Status: Published", "Halls, SUN/WED", "Instructors", "2026-CS-Y1", "SMP 1", "Sample Colleague" }) Assert.Contains(shown, text);
    }
}
