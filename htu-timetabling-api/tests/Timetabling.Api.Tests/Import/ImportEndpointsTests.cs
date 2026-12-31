using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Timetabling.Api.Imports;
using Timetabling.Api.Tests.Management;
using Timetabling.Domain;
using Timetabling.Domain.Entities;

namespace Timetabling.Api.Tests.Import;

/// <summary>
/// Excel upload with preview and confirmation (FR-020, FR-061, D-31, D-52, D-55, D-83; contract part C), on the imported
/// SourceData. Every test uses a term of its own, except those that show that Fall 2026/27 does not change.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class ImportEndpointsTests(ManagementFixture fixture) : IClassFixture<ManagementFixture>
{
    private static int year = 2030;

    private HttpClient Client => fixture.Client;
    private static Infrastructure.Data.TimetablingDbContext Db() => new TestDatabase().CreateContext();
    private static string FormPath => Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!, "Fall 2027 Inst (Responses).xlsx");

    private static async Task<Term> NewTermAsync(TermKind kind = TermKind.Fall)
    {
        await using var db = Db();
        var y = Interlocked.Increment(ref year);
        var term = new Term { Name = $"Sample {kind} {y}", Kind = kind, AcademicYearStart = y };
        db.Terms.Add(term);
        await db.SaveChangesAsync();
        return term;
    }

    private Task<HttpResponseMessage> UploadAsync(byte[] file, string kind, int termId, string name = "sample.xlsx", string? role = null)
    {
        var content = new MultipartFormDataContent { { new StringContent(kind), "kind" }, { new StringContent(termId.ToString()), "termId" } };
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(part, "file", name);
        var client = Client;
        if (role is not null) client.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, role);
        return client.PostAsync("/api/imports/preview", content);
    }

    private async Task<JsonElement> PreviewAsync(byte[] file, string kind, int termId, string name = "sample.xlsx")
    {
        using var response = await UploadAsync(file, kind, termId, name);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private Task<HttpResponseMessage> ConfirmAsync(JsonElement preview) => Client.PostAsync($"/api/imports/{preview.GetProperty("previewId").GetGuid()}/confirm", null);

    private static async Task<string> ProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(status == response.StatusCode, $"{response.StatusCode}: {text}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return JsonDocument.Parse(text).RootElement is var p && p.TryGetProperty("detail", out var d) ? d.GetString()! : p.GetProperty("title").GetString()!;
    }

    private static List<string> Messages(JsonElement preview, string severity) => preview.GetProperty("issues").EnumerateArray()
        .Where(i => i.GetProperty("severity").GetString() == severity).Select(i => i.GetProperty("message").GetString()!).ToList();

    private static int Count(JsonElement answer, string label) => answer.GetProperty("summary").EnumerateArray()
        .Where(s => s.GetProperty("label").GetString() == label).Select(s => s.GetProperty("count").GetInt32()).SingleOrDefault();

    /// <summary>Every row an import can touch, as text, so "nothing changed" means nothing at all.</summary>
    private static async Task<string> StateAsync()
    {
        await using var db = Db();
        return JsonSerializer.Serialize(new object[]
        {
            await db.Terms.AsNoTracking().OrderBy(x => x.Id).ToListAsync(),
            await db.Offerings.AsNoTracking().Include(o => o.Sections.OrderBy(s => s.Id)).OrderBy(x => x.Id).ToListAsync(),
            await db.TimetableVersions.AsNoTracking().Include(v => v.Assignments.OrderBy(a => a.Id)).OrderBy(x => x.Id).ToListAsync(),
            await db.Instructors.AsNoTracking().Include(i => i.Aliases.OrderBy(a => a.Id)).OrderBy(x => x.Id).ToListAsync(),
            await db.InstructorPreferences.AsNoTracking().OrderBy(x => x.Id).ToListAsync(),
            await db.Eligibilities.AsNoTracking().OrderBy(x => x.Id).ToListAsync(),
            await db.RemovedImportItems.AsNoTracking().OrderBy(x => x.Id).ToListAsync(),
        }, new JsonSerializerOptions { ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles });
    }

    private static async Task<List<string>> TimetableAsync(int termId)
    {
        await using var db = Db();
        var version = await db.TimetableVersions.Where(v => v.TermId == termId && v.Origin == VersionOrigin.Import).Select(v => v.Id).SingleAsync();
        return (await (from a in db.Assignments
                       where a.VersionId == version
                       join s in db.Sections on a.SectionId equals s.Id
                       join o in db.Offerings on s.OfferingId equals o.Id
                       select new { o.CourseGroupId, s.Number, a.DayPatternId, a.StartSlot, a.HallId, a.InstructorId }).ToListAsync())
            .Select(x => x.ToString()!).Order(StringComparer.Ordinal).ToList();
    }

    private static int PreviewFiles(ManagementFixture f) => Directory.GetFiles(f.Factory!.Services.GetRequiredService<PreviewStore>().Folder, "*.xlsx").Length;

    // ---------- Preview and confirmation ----------

    [DbFact]
    public async Task The_preview_saves_nothing_and_the_confirmation_imports_what_the_command_imports()
    {
        var term = await NewTermAsync();
        var before = await StateAsync();
        var preview = await PreviewAsync(await File.ReadAllBytesAsync(SourceData.Workbook(SourceData.Fall2026)), "Timetable", term.Id, @"C:\private\draft.xlsx");
        Assert.Equal(before, await StateAsync());

        Assert.True(preview.GetProperty("canImport").GetBoolean());
        Assert.Equal("draft.xlsx", preview.GetProperty("fileName").GetString());
        Assert.Equal("Timetable", preview.GetProperty("kind").GetString());
        Assert.Equal(term.Name, preview.GetProperty("termName").GetString());
        Assert.InRange(preview.GetProperty("expiresAt").GetDateTimeOffset(), DateTimeOffset.UtcNow.AddMinutes(25), DateTimeOffset.UtcNow.AddMinutes(31));
        Assert.Equal(149, Count(preview, "Sections"));
        Assert.Contains(Messages(preview, "Warning"), m => m.Contains("form responses can't be uploaded any more"));
        var waiting = PreviewFiles(fixture);

        using var confirmed = await ConfirmAsync(preview);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var result = await confirmed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(preview.GetProperty("summary").GetRawText(), result.GetProperty("summary").GetRawText());
        Assert.Equal(preview.GetProperty("issues").GetRawText(), result.GetProperty("issues").GetRawText());
        Assert.Equal(waiting - 1, PreviewFiles(fixture));

        Assert.Equal(await TimetableAsync(fixture.FallTermId), await TimetableAsync(term.Id));   // the same 149 placements as the import command
        await ProblemAsync(await ConfirmAsync(preview), HttpStatusCode.NotFound);                // a file is imported once
    }

    [DbFact]
    public async Task Only_missing_data_is_added_and_every_difference_is_listed()
    {
        var term = await NewTermAsync();
        int foc, edited;
        await using (var db = Db())
        {
            foc = (await db.CourseGroups.SingleAsync(g => g.Label == "FoC")).Id;
            var offering = new Offering { TermId = term.Id, CourseGroupId = foc, Sections = [new() { Number = 1, PlanningSize = 17, CapacityOverride = 1 }, new() { Number = 7 }] };
            db.Offerings.AddRange(offering, new Offering { TermId = term.Id, CourseGroupId = (await db.CourseGroups.SingleAsync(g => g.Label == "AI")).Id, Sections = [new() { Number = 1 }] });
            await db.SaveChangesAsync();
            edited = offering.Sections[0].Id;
        }
        var file = SampleFiles.Timetable(
        [
            ["SUN/WED", "IJC-01", "FoC 1", "X3", "FoC 2", ""],
            ["MON/THU", "S-207", "No such course 1", "", "DB 1", ""],
            ["SUN/MON/TUE/WED", "S-208", "DB 2", "", "DB 99999999999999999999", ""],
        ]);
        var preview = await PreviewAsync(file, "Timetable", term.Id);
        var info = Messages(preview, "Info");
        Assert.Contains("Added: 'FoC': section 2", info);
        Assert.Contains("Added: course 'DB': sections 1, 2", info);
        Assert.Contains(info, m => m.EndsWith("'FoC': section 7 of the term is not in the file"));
        Assert.Contains(info, m => m.EndsWith("course 'AI' of the term is not in the file"));
        var warnings = Messages(preview, "Warning");
        Assert.Contains("Unknown label: 'No such course 1'", warnings);
        Assert.Contains(warnings, m => m.Contains("'X3' for FoC 1"));                    // FR-023: placeholders
        Assert.Contains(warnings, m => m.Contains("'SUN/MON/TUE/WED'") && m.Contains("HC-012"));
        Assert.Contains(warnings, m => m.StartsWith("Unreadable cell"));

        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(preview)).StatusCode);
        await using var check = Db();
        var sections = await check.Offerings.Where(o => o.TermId == term.Id && o.CourseGroupId == foc).SelectMany(o => o.Sections).OrderBy(s => s.Number).ToListAsync();
        Assert.Equal([1, 2, 7], sections.Select(s => s.Number));
        Assert.Equal((edited, 17, 1), (sections[0].Id, sections[0].PlanningSize!.Value, sections[0].CapacityOverride));   // the screen edit is kept
        Assert.Null(sections[0].Provenance);
        Assert.Equal("Main!E2", $"{sections[1].Provenance!.SourceSheet}!{sections[1].Provenance!.SourceCell}");   // DATA-003
        Assert.True(await check.Offerings.AnyAsync(o => o.TermId == term.Id && o.CourseGroup!.Label == "AI"));
    }

    [DbFact]
    public async Task New_instructors_need_a_rank_and_a_stored_rank_is_kept()
    {
        var known = "Sample data: Known person";
        await using (var db = Db()) { db.Instructors.Add(new Instructor { Name = known, Rank = Rank.Professor }); await db.SaveChangesAsync(); }
        var term = await NewTermAsync();
        await using (var db = Db()) await db.Terms.Where(t => t.Id == term.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.AcademicYearStart, 2999));   // no later term
        var file = SampleFiles.Timetable([["SUN/WED", "S-207", "DB 1", "Sample data: With rank", "DB 2", "Sample data: No rank"], ["MON/THU", "S-207", "DB 3", known]],
            [("Sample data: With rank", 9), (known, 10)]);
        var preview = await PreviewAsync(file, "Timetable", term.Id);
        Assert.Equal(1, Count(preview, "Instructors added"));
        Assert.Contains("Added: instructor 'Sample data: With rank' (Lecturer)", Messages(preview, "Info"));
        Assert.Contains(Messages(preview, "Warning"), m => m == "Instructor without rank: 'Sample data: No rank'");
        Assert.Contains(Messages(preview, "Info"), m => m.EndsWith($"{known}: rank Professor, the file says Instructor"));
        await using (var db = Db()) Assert.False(await db.Instructors.AnyAsync(i => i.Name == "Sample data: With rank"));

        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(preview)).StatusCode);
        await using var check = Db();
        Assert.Equal(Rank.Lecturer, (await check.Instructors.SingleAsync(i => i.Name == "Sample data: With rank")).Rank);
        Assert.Equal(Rank.Professor, (await check.Instructors.SingleAsync(i => i.Name == known)).Rank);
        await check.Terms.Where(t => t.Id == term.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.AcademicYearStart, term.AcademicYearStart));

        // An earlier term is history: unknown names are only listed (D-23).
        var past = await NewTermAsync();
        await NewTermAsync();
        var history = await PreviewAsync(SampleFiles.Timetable([["SUN/WED", "S-207", "DB 1", "Sample data: Has left"]], [("Sample data: Has left", 9)]), "Timetable", past.Id);
        Assert.Equal(0, Count(history, "Instructors added"));
        Assert.Contains(Messages(history, "Warning"), m => m == "Instructor not in the current list: 'Sample data: Has left'");
    }

    // ---------- Terms with versions ----------

    /// <summary>D-52, D-83: an upload into a term with versions changes neither their assignments nor their figures A1 to A6.</summary>
    [DbTheory]
    [InlineData("Timetable")]
    [InlineData("FormResponses")]
    public async Task An_upload_never_changes_existing_versions(string kind)
    {
        async Task<string> FiguresAsync()
        {
            var text = "";
            foreach (var v in (await Client.GetFromJsonAsync<JsonElement>("/api/versions")).EnumerateArray().Where(v => v.GetProperty("termId").GetInt32() == fixture.FallTermId))
            {
                var id = v.GetProperty("id").GetGuid();
                text += await Client.GetStringAsync($"/api/versions/{id}/assignments") + await Client.GetStringAsync($"/api/versions/{id}/acceptance");
            }
            return text;
        }
        var (figures, state) = (await FiguresAsync(), await StateAsync());
        Assert.Contains("a1HardViolations", figures);

        // Another term's file: many new and missing sections. For the form one person who has not answered yet.
        string person;
        await using (var db = Db()) person = (await db.Instructors.FirstAsync(i => i.IsActive && !db.InstructorPreferences.Any(p => p.InstructorId == i.Id && p.TermId == fixture.FallTermId))).Name;
        var file = kind == "Timetable" ? await File.ReadAllBytesAsync(SourceData.Workbook(SourceData.Fall2025)) : SampleFiles.Form([person, "", "08:30-10:00", "No", "Time"]);
        var preview = await PreviewAsync(file, kind, fixture.FallTermId);
        Assert.False(preview.GetProperty("canImport").GetBoolean());
        Assert.Contains("already has", Assert.Single(Messages(preview, "Error")));
        Assert.Contains(Messages(preview, "Info"), m => m.StartsWith("In the file only (not added)"));
        await ProblemAsync(await ConfirmAsync(preview), HttpStatusCode.Conflict);

        // And an import into another term leaves them alone too.
        var other = await PreviewAsync(kind == "Timetable" ? file : SampleFiles.Form([person, "", "08:30-10:00", "No", "Time"]), kind, (await NewTermAsync()).Id);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(other)).StatusCode);

        Assert.Equal(figures, await FiguresAsync());
        Assert.NotEqual(state, await StateAsync());   // only the other term has new rows
    }

    // ---------- Form responses ----------

    [DbFact]
    public async Task Form_answers_are_added_carried_over_ones_replaced_and_own_ones_kept()
    {
        var term = await NewTermAsync();
        int own, carried, db1, ai;
        await using (var db = Db())
        {
            var people = new[] { "Own", "Carried", "New" }.Select(n => new Instructor { Name = $"Sample data: Form {n} {term.Id}", Rank = Rank.Lecturer }).ToList();
            db.AddRange(people);
            await db.SaveChangesAsync();
            (own, carried) = (people[0].Id, people[1].Id);
            (db1, ai) = ((await db.CourseGroups.SingleAsync(g => g.Label == "DB")).Id, (await db.CourseGroups.SingleAsync(g => g.Label == "AI")).Id);
            db.AddRange(new InstructorPreference { InstructorId = own, TermId = term.Id, PreferredSlots = [3], OkWithSaturday = true },
                new InstructorPreference { InstructorId = carried, TermId = term.Id, PreferredSlots = [4], CarriedFromTermId = fixture.FallTermId },
                new Eligibility { InstructorId = own, TermId = term.Id, CourseGroupId = ai, Source = EligibilitySource.Ticked },
                new Eligibility { InstructorId = carried, TermId = term.Id, CourseGroupId = ai, Source = EligibilitySource.Ticked, CarriedFromTermId = fixture.FallTermId },
                new RemovedImportItem { Kind = RemovedItemKind.EligibleCourse, CourseGroupId = db1, InstructorId = carried, TermId = term.Id, RemovedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }
        string title;
        await using (var db = Db()) title = (await db.CourseGroups.SingleAsync(g => g.Id == db1)).Title;
        string[] Answer(string who) => [$"Sample data: Form {who} {term.Id}", title, "08:30-10:00, 10:00-11:30", "No", "Course"];
        var preview = await PreviewAsync(SampleFiles.Form(Answer("Own"), Answer("Carried"), Answer("New"), Answer("Nobody")), "FormResponses", term.Id);
        Assert.Equal(2, Count(preview, "Preferences"));
        Assert.Contains(Messages(preview, "Info"), m => m.Contains("Form Own") && m.EndsWith("the file has other answers for preferred slots, Saturday, priority"));
        Assert.Contains(Messages(preview, "Warning"), m => m.StartsWith("Response not matched") && m.Contains("Form Nobody"));
        Assert.Contains(Messages(preview, "Info"), m => m.StartsWith("Skipped: removed by administrator"));

        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(preview)).StatusCode);
        await using var check = Db();
        var answers = await check.InstructorPreferences.Include(p => p.Instructor).Where(p => p.TermId == term.Id).ToDictionaryAsync(p => p.InstructorId);
        Assert.Equal([3], answers[own].PreferredSlots);                                   // D-52: the stored answer is kept
        Assert.Equal([1, 2], answers[carried].PreferredSlots);                            // D-55: replaces the provisional one
        Assert.Null(answers[carried].CarriedFromTermId);
        Assert.Equal(3, answers.Count);
        var ticked = await check.Eligibilities.Where(e => e.TermId == term.Id).Select(e => new { e.InstructorId, e.CourseGroupId }).ToListAsync();
        Assert.Contains(ticked, e => e.InstructorId == own && e.CourseGroupId == ai);
        Assert.DoesNotContain(ticked, e => e.InstructorId == carried);                    // old tick replaced, removed course not added

        // The same file again has nothing new.
        var again = await PreviewAsync(SampleFiles.Form(Answer("Own"), Answer("Carried")), "FormResponses", term.Id);
        Assert.False(again.GetProperty("canImport").GetBoolean());
    }

    [DbFact]
    public async Task The_real_form_file_can_be_uploaded()
    {
        var term = await NewTermAsync();
        var preview = await PreviewAsync(await File.ReadAllBytesAsync(FormPath), "FormResponses", term.Id);
        await using var db = Db();
        Assert.Equal(await db.InstructorPreferences.CountAsync(p => p.TermId == fixture.FallTermId), Count(preview, "Preferences"));
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(preview)).StatusCode);
        Assert.Equal(await db.Eligibilities.CountAsync(e => e.TermId == fixture.FallTermId && e.Source == EligibilitySource.Ticked),
            await db.Eligibilities.CountAsync(e => e.TermId == term.Id && e.Source == EligibilitySource.Ticked));
    }

    /// <summary>D-52: someone renamed on the screens is not added again under the old name that the form list knows.</summary>
    [DbFact]
    public async Task A_renamed_instructor_is_listed_and_not_added_twice()
    {
        var term = await NewTermAsync();
        await using var db = Db();
        var person = await db.Instructors.Include(i => i.Aliases).SingleAsync(i => i.Name == PrivateNames.Aliased);   // has a rank in spec §12.5
        var aliases = person.Aliases.Select(a => a.Alias).ToList();
        person.Name = "Sample data: Renamed";
        person.Aliases.Clear();
        await db.SaveChangesAsync();
        try
        {
            var preview = await PreviewAsync(await File.ReadAllBytesAsync(FormPath), "FormResponses", term.Id);
            Assert.Equal(0, Count(preview, "Instructors added"));
            Assert.Contains($"Instructor not in the current list: '{PrivateNames.Aliased}' answered the form", Messages(preview, "Warning"));
        }
        finally
        {
            person.Name = PrivateNames.Aliased;
            person.Aliases.AddRange(aliases.Select(a => new InstructorAlias { Alias = a }));
            await db.SaveChangesAsync();
        }
    }

    // ---------- Refusals ----------

    [DbFact]
    public async Task Files_of_another_kind_or_layout_get_a_clear_400()
    {
        var term = await NewTermAsync();
        var timetable = SampleFiles.Timetable([["SUN/WED", "S-207", "DB 1", ""]]);
        var before = await StateAsync();
        async Task Refused(byte[] file, string kind, string reason, string name = "a.xlsx") =>
            Assert.Contains(reason, await ProblemAsync(await UploadAsync(file, kind, term.Id, name), HttpStatusCode.BadRequest));

        await Refused(timetable, "FormResponses", "no sheet 'Form Responses 1'");
        await Refused(SampleFiles.Form(["x"]), "Timetable", "no sheet 'Main'");
        await Refused(SampleFiles.Bytes(wb => wb.AddWorksheet("Main").Cell(1, 1).Value = "Something else"), "Timetable", "Row 1 of sheet 'Main'");
        await Refused(SampleFiles.Bytes(wb => wb.AddWorksheet("Main")), "Timetable", "Row 1 of sheet 'Main'");
        await Refused(SampleFiles.Bytes(wb => wb.AddWorksheet("Form Responses 1").Cell(1, 2).Value = "Name"), "FormResponses", "Column C");
        await Refused(SampleFiles.Bytes(wb => { var ws = wb.AddWorksheet("Main"); ws.Cell(1, 1).Value = "Days"; ws.Cell(900000, 1).Value = "x"; }), "Timetable", "more than 2000 rows");
        await Refused(SampleFiles.WithPart(timetable, "xl/workbook.xml", "<not-a-workbook"u8.ToArray(), replace: true), "Timetable", "can't be read");
        await Refused(timetable, "Timetable", "macros", "a.xlsm");
        await Refused("hello"u8.ToArray(), "Timetable", "not an Excel workbook");
        await Refused(new byte[10 * 1024 * 1024 + 1], "Timetable", "10 MB");
        await ProblemAsync(await UploadAsync(timetable, "Students", term.Id), HttpStatusCode.BadRequest);
        await ProblemAsync(await UploadAsync(timetable, "7", term.Id), HttpStatusCode.BadRequest);
        await ProblemAsync(await UploadAsync(timetable, "Timetable", 999999), HttpStatusCode.BadRequest);
        await ProblemAsync(await Client.PostAsync("/api/imports/preview", new MultipartFormDataContent { { new StringContent("Timetable"), "kind" } }), HttpStatusCode.BadRequest);
        Assert.Equal(before, await StateAsync());

        // Readable, but with nothing the system knows: a preview with the reason, not an empty version.
        var nothing = await PreviewAsync(SampleFiles.Timetable([["SUN/WED", "S-207", "Unknown 1", ""]]), "Timetable", term.Id);
        Assert.False(nothing.GetProperty("canImport").GetBoolean());
    }

    [DbFact]
    public async Task Only_the_administrator_uploads()
    {
        var file = SampleFiles.Timetable([["SUN/WED", "S-207", "DB 1", ""]]);
        foreach (var (role, status) in new[] { ("Dean", HttpStatusCode.Forbidden), ("Instructor", HttpStatusCode.Forbidden), ("Student", HttpStatusCode.Forbidden), ("none", HttpStatusCode.Unauthorized) })
            Assert.Equal(status, (await UploadAsync(file, "Timetable", fixture.FallTermId, role: role)).StatusCode);
    }

    [DbFact]
    public async Task Nothing_is_imported_when_the_data_changed_since_the_preview()
    {
        var term = await NewTermAsync();
        var file = SampleFiles.Timetable([["SUN/WED", "S-207", "DB 1", ""]]);
        var preview = await PreviewAsync(file, "Timetable", term.Id);
        await using (var db = Db())
        {
            db.Offerings.Add(new Offering { TermId = term.Id, CourseGroupId = (await db.CourseGroups.SingleAsync(g => g.Label == "AI")).Id, Sections = [new() { Number = 1 }] });
            await db.SaveChangesAsync();
        }
        Assert.Contains("Upload the file again", await ProblemAsync(await ConfirmAsync(preview), HttpStatusCode.Conflict));
        await using (var db = Db()) Assert.False(await db.TimetableVersions.AnyAsync(v => v.TermId == term.Id));
        await ProblemAsync(await ConfirmAsync(preview), HttpStatusCode.NotFound);

        // Two previews of the same file: only the first confirmation counts.
        var (first, second) = (await PreviewAsync(file, "Timetable", term.Id), await PreviewAsync(file, "Timetable", term.Id));
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(first)).StatusCode);
        await ProblemAsync(await ConfirmAsync(second), HttpStatusCode.Conflict);
        await using (var db = Db()) Assert.Equal(1, await db.TimetableVersions.CountAsync(v => v.TermId == term.Id));
    }

    /// <summary>D-52, D-83: a section the administrator deactivated stays inactive and is left out of the uploaded timetable.</summary>
    [DbFact]
    public async Task An_inactive_section_stays_out_of_an_uploaded_timetable()
    {
        var term = await NewTermAsync();
        await using (var db = Db())
        {
            db.Offerings.Add(new Offering { TermId = term.Id, CourseGroupId = (await db.CourseGroups.SingleAsync(g => g.Label == "DB")).Id, Sections = [new() { Number = 1, IsActive = false }] });
            await db.SaveChangesAsync();
        }
        var preview = await PreviewAsync(SampleFiles.Timetable([["SUN/WED", "S-207", "DB 1", ""], ["MON/THU", "S-207", "DB 2", ""]]), "Timetable", term.Id);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(preview)).StatusCode);
        await using var after = Db();
        Assert.False((await after.Sections.SingleAsync(s => s.Number == 1 && after.Offerings.Any(o => o.Id == s.OfferingId && o.TermId == term.Id))).IsActive);
        var placed = await after.TimetableVersions.Where(v => v.TermId == term.Id).SelectMany(v => v.Assignments).Select(a => a.Section!.Number).ToListAsync();
        Assert.Equal([2], placed);
    }

    [DbFact]
    public async Task No_import_during_a_run_or_another_import()
    {
        var term = await NewTermAsync();
        var file = SampleFiles.Timetable([["SUN/WED", "S-207", "DB 1", ""]]);
        var preview = await PreviewAsync(file, "Timetable", term.Id);

        using (fixture.Factory!.Services.GetRequiredService<ImportGate>().TryEnter())
        {
            Assert.Contains("one file", await ProblemAsync(await UploadAsync(file, "Timetable", term.Id), HttpStatusCode.Conflict));
            Assert.Contains("one file", await ProblemAsync(await ConfirmAsync(preview), HttpStatusCode.Conflict));
        }

        var run = new Run { Id = Guid.NewGuid(), TermId = fixture.FallTermId, Engine = RunEngine.CpSat, TimeLimitSeconds = 1, Workers = 1, Seed = 1, CreatedAt = DateTimeOffset.UtcNow };
        await using var db = Db();
        db.Runs.Add(run);
        foreach (var status in new[] { RunStatus.Queued, RunStatus.Running })
        {
            run.Status = status;   // only stored: the worker of this server does not know it
            await db.SaveChangesAsync();
            Assert.Contains("run", await ProblemAsync(await UploadAsync(file, "Timetable", term.Id), HttpStatusCode.Conflict));
            Assert.Contains("run", await ProblemAsync(await ConfirmAsync(preview), HttpStatusCode.Conflict));
        }
        db.Runs.Remove(run);
        await db.SaveChangesAsync();

        // Someone saves the same tables for longer than the import waits.
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE runs IN ROW EXCLUSIVE MODE");
            Assert.Contains("Try again", await ProblemAsync(await ConfirmAsync(preview), HttpStatusCode.Conflict));
        }
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(preview)).StatusCode);   // the preview was kept
    }
}
