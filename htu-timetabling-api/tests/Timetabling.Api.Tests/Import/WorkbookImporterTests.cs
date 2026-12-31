using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Import.Reference;
using Timetabling.Infrastructure.Import.Workbook;

namespace Timetabling.Api.Tests.Import;

/// <summary>
/// Real instructor names some tests look up. They are private, so they stand in <c>SourceData/test-names.json</c>
/// (not in Git), like the workbooks these tests read.
/// </summary>
internal static class PrivateNames
{
    private static readonly Dictionary<string, string> Names = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!, "test-names.json")))!;

    /// <summary>Has a rank in spec §12.5 and an alias (D-37).</summary>
    public static string Aliased => Names["aliased"];
    public static string AliasSpelling => Names["aliasSpelling"];
    /// <summary>Has courses allowed by the administrator (D-41).</summary>
    public static string Allowed => Names["allowed"];
    public static string Other => Names["other"];
}

internal static class SourceData
{
    /// <summary>The repository's SourceData folder (macro-free copies; read-only).</summary>
    public static string Workbook(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var p = Path.Combine(dir.FullName, "SourceData", "Workbooks", name);
            if (File.Exists(p)) return p;
        }
        throw new FileNotFoundException($"SourceData/Workbooks/{name} not found above {AppContext.BaseDirectory}.");
    }

    public const string Fall2026 = "Fall2027-2026-2.xlsx";
    public const string Fall2025 = "Fall2025-2026-4.xlsx";
    public const string Summer2026 = "Summer2026-2.xlsx";
}

/// <summary>Sheet Main of the Fall 2026/27 draft parsed as in the benchmark build (D-41). No database needed.</summary>
public class MainSheetTests
{
    private static readonly ImportReference R = ImportReference.Load();

    private static List<MainCell> Fall2026(ImportReport report)
    {
        using var wb = new XLWorkbook(SourceData.Workbook(SourceData.Fall2026));
        var meeting = R.CourseGroups.ToDictionary(g => g.Label, g => (int?)g.MeetingSlots);
        var cells = MainSheet.Read(wb.Worksheet("Main"), R, report);
        return MainSheet.ApplyDuplicateRule(cells, l => meeting.GetValueOrDefault(l), report);
    }

    [Fact]
    public void Fall_2026_draft_matches_the_benchmark()
    {
        var report = new ImportReport();
        var cells = Fall2026(report);

        Assert.Equal(149, cells.Count);
        Assert.Equal(149, cells.Select(c => (c.Label, c.Section)).Distinct().Count());
        Assert.Equal(43, cells.Select(c => c.Label).Distinct().Count());
        Assert.Equal(31, cells.Count(c => c.Instructor is null));                 // A5 baseline
        Assert.Equal(34, cells.Where(c => c.Instructor is not null).Select(c => c.Instructor).Distinct().Count());
        Assert.Equal(6, report.Issues.Count(i => i.Kind == "Same section in two cells"));
    }

    [Theory]
    [InlineData("Game Design")]
    [InlineData("Games Eng.")]
    public void Two_consecutive_slots_of_a_block_course_are_one_3_hour_section(string label)
    {
        var block = Assert.Single(Fall2026(new ImportReport()), c => c.Label == label && c.Section == 1);
        Assert.Equal(2, block.Length);
    }

    [Theory]
    [InlineData("Planning")]
    [InlineData("DS Prog.")]
    [InlineData("Prin. DS")]
    [InlineData("Org.")]
    public void Other_duplicates_become_the_next_section_number(string label)
    {
        var cells = Fall2026(new ImportReport()).Where(c => c.Label == label).ToList();
        var renumbered = Assert.Single(cells, c => c.RenumberedFrom is not null);
        Assert.Equal(cells.Max(c => c.Section), renumbered.Section);
        Assert.Equal(cells.Count, cells.Select(c => c.Section).Distinct().Count());
    }

    [Fact]
    public void Placeholders_and_aliases_are_resolved()
    {
        Assert.Null(R.CanonicalInstructor("X3"));
        Assert.Null(R.CanonicalInstructor("Please Select"));
        Assert.Null(R.CanonicalInstructor("  "));
        Assert.Equal(PrivateNames.Aliased, R.CanonicalInstructor(PrivateNames.AliasSpelling.Replace(" ", "  ") + " "));
        Assert.Equal(PrivateNames.Other, R.CanonicalInstructor(PrivateNames.Other + " "));
    }
}

/// <summary>WorkbookImporter against PostgreSQL (FR-020, DATA-003, D-21, D-23, D-41).</summary>
[Collection(DatabaseCollection.Name)]
public class WorkbookImporterTests(TestDatabase database)
{
    private static readonly ImportReference R = ImportReference.Load();

    private async Task<(Term Term, ImportReport Report)> ImportFall2026()
    {
        await using (var db = database.CreateContext()) await new ReferenceImporter(db).ImportAsync(R);
        await using var ctx = database.CreateContext();
        var term = await ctx.Terms.SingleOrDefaultAsync(t => t.Name == "Fall 2026/27")
                   ?? new Term { Name = "Fall 2026/27", Kind = TermKind.Fall, AcademicYearStart = 2026 };
        var report = await new WorkbookImporter(ctx, R).ImportAsync(term, SourceData.Workbook(SourceData.Fall2026), WorkbookRole.CurrentTerm);
        return (term, report);
    }

    [DbFact]
    public async Task Imports_the_Fall_2026_draft_and_is_repeatable()
    {
        await database.ResetAsync();   // counts below assume only this workbook was imported
        var (term, report) = await ImportFall2026();
        Assert.Equal(149, report.Counts["Sections"]);
        Assert.Equal(149, report.Counts["Assignments"]);
        Assert.Equal(31, report.Counts["Assignments without instructor"]);
        Assert.Equal(43, report.Counts["Course groups offered"]);
        Assert.DoesNotContain(report.Issues, i => i.Kind is "Unknown label" or "Instructor without rank" or "Unknown day pattern"
                                                  or "Hall not in the SCI list (D-18)" or "No hall");

        (_, var again) = await ImportFall2026();
        Assert.Equal(149, again.Counts["Sections"]);
        Assert.False(again.Counts.ContainsKey("Instructors added"));

        await using var db = database.CreateContext();
        Assert.Equal(149, await db.Sections.CountAsync(s => db.Offerings.Any(o => o.Id == s.OfferingId && o.TermId == term.Id)));
        Assert.Equal(34, await db.Instructors.CountAsync());
        var version = await db.TimetableVersions.Include(v => v.Assignments).SingleAsync(v => v.TermId == term.Id);
        Assert.Equal(VersionOrigin.Import, version.Origin);
        Assert.Equal(149, version.Assignments.Count);

        // §12.5 rank replaces the workbook's entry under the other spelling; the alias is kept (D-37).
        var aliased = await db.Instructors.Include(i => i.Aliases).SingleAsync(i => i.Name == PrivateNames.Aliased);
        Assert.Equal(Rank.AssistantInstructor, aliased.Rank);
        Assert.Contains(aliased.Aliases, a => a.Alias == PrivateNames.AliasSpelling);

        // DATA-003 provenance.
        var section = await db.Sections.FirstAsync(s => db.Offerings.Any(o => o.Id == s.OfferingId && o.TermId == term.Id));
        Assert.Equal(SourceData.Fall2026, section.Provenance!.SourceFile);
        Assert.Equal("Main", section.Provenance.SourceSheet);
    }

    [DbFact]
    public async Task History_workbooks_match_instructors_without_creating_them()
    {
        await database.ResetAsync();   // the history terms must not exist yet
        await ImportFall2026();
        await using var db = database.CreateContext();
        var before = await db.Instructors.CountAsync();

        var fall25 = new Term { Name = "Fall 2025/26", Kind = TermKind.Fall, AcademicYearStart = 2025 };
        var r25 = await new WorkbookImporter(db, R).ImportAsync(fall25, SourceData.Workbook(SourceData.Fall2025), WorkbookRole.History);
        var summer = new Term { Name = "Summer 2026", Kind = TermKind.Summer, AcademicYearStart = 2025 };
        var r26 = await new WorkbookImporter(db, R).ImportAsync(summer, SourceData.Workbook(SourceData.Summer2026), WorkbookRole.History);

        Assert.Equal(before, await db.Instructors.CountAsync());
        Assert.Equal(146, r25.Counts["Assignments"] + CountDropped(r25));
        Assert.DoesNotContain(r25.Issues.Concat(r26.Issues), i => i.Kind is "Unknown label" or "Unknown day pattern");
        Assert.Contains(r26.Issues, i => i.Kind == "Hall not in the SCI list (D-18)" && i.Item.StartsWith("'W-20"));
        Assert.Contains(r25.Issues, i => i.Kind == "Instructor not in the current list");
    }

    /// <summary>Cells merged into a 3-hour block by the duplicate rule (one per block issue).</summary>
    private static int CountDropped(ImportReport r) =>
        r.Issues.Count(i => i.Kind == "Same section in two cells" && i.Source!.Contains("3-hour"));
}
