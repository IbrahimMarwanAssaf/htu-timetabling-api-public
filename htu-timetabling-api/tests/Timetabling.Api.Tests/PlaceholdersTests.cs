using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Tests.Import;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Export;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Import.Placeholders;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Model;
using Eligibility = Timetabling.Domain.Entities.Eligibility;

namespace Timetabling.Api.Tests;

/// <summary>
/// Placeholder events and Bootcamp (HC-027, HC-029, FR-056, D-09, D-43) from the file to the published timetable, on sample
/// data: one SCI course with three sections and three invented courses of other schools. Each test starts from an empty
/// database and the class empties it again at the end.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class PlaceholdersTests(TestDatabase database) : IAsyncLifetime
{
    private const int SunWed = 1, MonThu = 2, CampSunWed = 7;
    private const string TermName = "Fall 2026/27";

    private TestApiFactory? factory;
    private int termId;
    private int instructorId;

    /// <summary>English: agreed times, section 2 in S-207. Arabic: proposed. Camp: Bootcamp, agreed, in S-209.</summary>
    private const string FileText = """
        { "sampleData": true, "placeholders": [
          { "label": "T English", "title": "Sample data: English", "codes": ["T-1"], "mode": "Agreed", "meetingSlots": 1,
            "groups": [{ "program": "CS", "plan": 2026, "yearLevel": 1 }],
            "sections": [ { "number": 1, "agreed": { "days": "SUN/WED", "slot": 2 } },
                          { "number": 2, "size": 25, "hall": "S207", "agreed": { "days": "MON/THU", "slot": 4 } } ] },
          { "label": "T Arabic", "title": "Sample data: Arabic", "mode": "Proposed", "meetingSlots": 1,
            "groups": [{ "program": "CS", "plan": 2026, "yearLevel": 1 }], "sections": [{ "number": 1 }] },
          { "label": "T Camp", "title": "Sample data: Bootcamp", "mode": "Agreed", "meetingSlots": 2, "bootcamp": true,
            "groups": [{ "program": "CS", "plan": 2026, "yearLevel": 1 }],
            "sections": [{ "number": 1, "hall": "S-209", "agreed": { "days": "SUN/WED+TUE", "slot": 4, "sessionSlot": 6 } }] }
        ] }
        """;

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(TestDatabase.ConnectionString)) return;
        await database.ResetAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        factory = new TestApiFactory();

        await using var db = database.CreateContext();
        var term = new Term { Name = TermName, Kind = TermKind.Fall, AcademicYearStart = 2026 };
        var course = new CourseGroup { Label = "T SCI", Title = "Sample course", SectionLimit = 24 };
        var instructor = new Instructor { Name = "Sample instructor", Rank = Rank.AssistantProfessor };
        db.AddRange(term, course, instructor);
        db.Add(new ClashGroup { Name = "2026-CS-Y1", Program = StudyProgram.CS, Plan = PlanVersion.Plan2026, YearLevel = 1, Courses = [course] });
        await db.SaveChangesAsync();
        db.Add(new Eligibility { InstructorId = instructor.Id, CourseGroupId = course.Id, Source = EligibilitySource.Ticked, TermId = term.Id });
        db.Add(new Offering { TermId = term.Id, CourseGroupId = course.Id, Sections = [new() { Number = 1 }, new() { Number = 2 }, new() { Number = 3 }] });
        await db.SaveChangesAsync();
        (termId, instructorId) = (term.Id, instructor.Id);
    }

    public async Task DisposeAsync()
    {
        if (factory is null) return;
        await factory.DisposeAsync();
        await database.ResetAsync();
    }

    // ---- helpers

    private Task<ImportReport> EnterAsync(string text = FileText, bool replace = false) => EnterAsync(termId, PlaceholderFile.Parse(text), replace);

    private async Task<ImportReport> EnterAsync(int term, PlaceholderFile file, bool replace = false)
    {
        await using var db = database.CreateContext();
        return await new PlaceholderImporter(db).ImportAsync(await db.Terms.SingleAsync(t => t.Id == term), file, "test.json", replace);
    }

    private async Task<int> SectionAsync(string label, int number = 1)
    {
        await using var db = database.CreateContext();
        return await db.Offerings.Where(o => o.TermId == termId && o.CourseGroup!.Label == label).SelectMany(o => o.Sections)
            .Where(s => s.Number == number).Select(s => s.Id).SingleAsync();
    }

    private async Task<int> CourseAsync(string label)
    {
        await using var db = database.CreateContext();
        return await db.CourseGroups.Where(g => g.Label == label).Select(g => g.Id).SingleAsync();
    }

    private async Task<ProblemInstance> InstanceAsync()
    {
        await using var db = database.CreateContext();
        return await new ProblemInstanceBuilder(db).BuildAsync(termId);
    }

    /// <summary>Everything the file writes, as text, to compare before and after.</summary>
    private async Task<string> StateAsync()
    {
        await using var db = database.CreateContext();
        var groups = await db.CourseGroups.AsNoTracking().Include(g => g.Codes).OrderBy(g => g.Id).ToListAsync();
        var sections = await db.Sections.AsNoTracking().Include(s => s.Placeholder).OrderBy(s => s.Id).ToListAsync();
        var clash = await db.ClashGroups.AsNoTracking().Include(c => c.Courses).OrderBy(c => c.Id).ToListAsync();
        return JsonSerializer.Serialize(new
        {
            groups = groups.Select(g => new { g.Id, g.Label, g.Title, g.IsPlaceholder, g.IsBootcamp, g.MeetingSlots, Codes = g.Codes.Select(c => c.Code).Order() }),
            sections = sections.Select(s => new { s.Id, s.OfferingId, s.Number, s.PlanningSize, s.Placeholder }),
            clash = clash.Select(c => new { c.Name, Courses = c.Courses.Select(g => g.Id).Order() }),
        });
    }

    private HttpClient As(string role)
    {
        var client = factory!.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, role);
        return client;
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == expected, $"Expected {expected}, got {r.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private static async Task RefusedAsync(HttpResponseMessage r, string ruleId) =>
        Assert.Equal(ruleId, (await ReadAsync(r, HttpStatusCode.UnprocessableEntity)).GetProperty("ruleId").GetString());

    /// <summary>Solves the term through the API and returns the saved version.</summary>
    private static async Task<Guid> SolveAsync(HttpClient client, object body)
    {
        var run = await ReadAsync(await client.PostAsJsonAsync("/api/runs", body), HttpStatusCode.Accepted);
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (run.GetProperty("status").GetString() is "Queued" or "Running" && DateTime.UtcNow < deadline)
        {
            await Task.Delay(200);
            run = await client.GetFromJsonAsync<JsonElement>($"/api/runs/{run.GetProperty("id").GetGuid()}");
        }
        Assert.True(run.GetProperty("status").GetString() == "Completed", run.ToString());
        return run.GetProperty("resultVersionId").GetGuid();
    }

    private static async Task<Dictionary<int, JsonElement>> RowsAsync(HttpClient client, Guid versionId) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/versions/{versionId}/assignments")).EnumerateArray()
            .ToDictionary(a => a.GetProperty("sectionId").GetInt32());

    private static object Move(int pattern, int slot, int? hall = null, int? instructor = null, int? session = null, bool lockTime = false) =>
        new { dayPatternId = pattern, startSlot = slot, hallId = hall, instructorId = instructor, sessionSlot = session, lockTime, lockHall = false, lockInstructor = false };

    // ---- entering the data

    [DbFact]
    public async Task HC_029_the_file_becomes_sections_with_agreed_times_halls_and_clash_groups()
    {
        Assert.DoesNotContain((await InstanceAsync()).Patterns, p => p.IsBootcamp);   // D-41: nothing changes without a Bootcamp

        var report = await EnterAsync();
        Assert.Empty(report.Issues);
        Assert.Equal((3, 4), (report.Counts["Placeholder courses added"], report.Counts["Placeholder sections added"]));

        var i = await InstanceAsync();
        Assert.Equal(2, i.Patterns.Count(p => p is { IsBootcamp: true, Allowed: true }));
        SectionInfo S(string label, int number = 1) => i.Sections.Single(s => s.Number == number && i.Courses.Single(c => c.Id == s.CourseId).Label == label);
        Assert.Equal((new StartOption(SunWed, 2), null, 0), (S("T English").AgreedTime!.Value, S("T English").AssignedHallId, S("T English").Size));
        Assert.Equal((new StartOption(MonThu, 4), 1, 25), (S("T English", 2).AgreedTime!.Value, S("T English", 2).AssignedHallId, S("T English", 2).Size));
        Assert.Null(S("T Arabic").AgreedTime);
        Assert.Equal(new StartOption(CampSunWed, 4, 6), S("T Camp").AgreedTime);
        Assert.Equal(["T Camp"], i.Courses.Where(c => c.IsBootcamp).Select(c => c.Label));
        Assert.Equal(["T Arabic", "T Camp", "T English"], i.Courses.Where(c => c.IsPlaceholder).Select(c => c.Label).Order());
        Assert.Equal(4, i.ClashGroups.Single().CourseIds.Count);
        Assert.Equal((null, null), (S("T SCI").AgreedTime, S("T SCI").AssignedHallId));
    }

    [DbFact]
    public async Task D_52_running_the_file_again_adds_nothing_and_keeps_the_administrators_changes()
    {
        await EnterAsync();
        var state = await StateAsync();
        var again = await EnterAsync();
        Assert.Empty(again.Counts);
        Assert.Empty(again.Issues);
        Assert.Equal(state, await StateAsync());

        // Changed on the screens: title, codes, size, one more section. Removed from the term: Arabic.
        var admin = As("Admin");
        var english = await CourseAsync("T English");
        await ReadAsync(await admin.PutAsJsonAsync($"/api/course-groups/{english}", new
        {
            title = "Changed", pearson = "None", needsComputers = false, isOnline = false, meetingSlots = 1,
            codes = new[] { "T-1", "T-2" }, fixedHallIds = Array.Empty<int>(),
        }));
        await ReadAsync(await admin.PutAsJsonAsync($"/api/sections/{await SectionAsync("T English", 2)}", new { planningSize = 27, capacityOverride = 0 }));
        await ReadAsync(await admin.PutAsJsonAsync($"/api/offerings/{termId}/{english}/section-count", new { count = 3 }));
        var arabic = await CourseAsync("T Arabic");
        await ReadAsync(await admin.DeleteAsync($"/api/offerings/{termId}/{arabic}"), HttpStatusCode.NoContent);
        state = await StateAsync();

        var kept = await EnterAsync();
        Assert.Empty(kept.Counts);
        Assert.Equal(state, await StateAsync());
        Assert.Equal(4, kept.Issues.Count(i => i.Kind == ReferenceImporter.DifferenceKind && i.Item.StartsWith("T English", StringComparison.Ordinal)));
        Assert.Contains("removed by test", Assert.Single(kept.Issues, i => i.Kind == RemovalRecords.SkippedKind).Item);

        // Offered again on the screen: the removal is forgotten. With replace the file's values win, but no section is deleted.
        await ReadAsync(await admin.PostAsJsonAsync($"/api/offerings/{termId}", new { courseGroupId = arabic, sectionCount = 1 }), HttpStatusCode.Created);
        Assert.DoesNotContain((await EnterAsync()).Issues, i => i.Kind == RemovalRecords.SkippedKind);
        await EnterAsync(replace: true);
        var extra = Assert.Single((await EnterAsync()).Issues);
        Assert.Contains("section 3 is not in the file", extra.Item);
    }

    [DbFact]
    public async Task D_09_a_proposed_time_can_become_agreed_and_an_agreed_one_changes_only_with_replace()
    {
        await EnterAsync();
        var agreed = FileText.Replace("\"mode\": \"Proposed\"", "\"mode\": \"Agreed\"")
            .Replace("\"sections\": [{ \"number\": 1 }]", "\"sections\": [{ \"number\": 1, \"agreed\": { \"days\": \"SAT/TUE\", \"slot\": 1 } }]");
        var report = await EnterAsync(agreed);
        Assert.Equal(1, report.Counts["Agreed times added"]);
        Assert.Empty(report.Issues);

        var later = agreed.Replace("\"slot\": 1 }", "\"slot\": 5 }");
        Assert.Contains("SAT/TUE slot 1", Assert.Single((await EnterAsync(later)).Issues).Item);
        await EnterAsync(later, replace: true);
        Assert.Equal(new StartOption(3, 5), (await InstanceAsync()).Sections.Single(s => s.AgreedTime?.PatternId == 3).AgreedTime);
        await EnterAsync(replace: true);   // and back to proposed
        Assert.DoesNotContain((await InstanceAsync()).Sections, s => s.AgreedTime?.PatternId == 3);
    }

    [DbTheory]
    [InlineData("\"days\": \"SUN/WED+TUE\"", "\"days\": \"MON/THU\"", "HC-027")]
    [InlineData("\"days\": \"MON/THU\"", "\"days\": \"MON/THU+SAT\"", "HC-027")]
    [InlineData("\"days\": \"MON/THU\"", "\"days\": \"MON/WED\"", "HC-012")]                  // a Summer pattern
    [InlineData(", \"sessionSlot\": 6", "", "HC-027")]
    [InlineData("\"slot\": 4, \"sessionSlot\": 6", "\"slot\": 6, \"sessionSlot\": 6", "HC-013")]
    [InlineData("\"hall\": \"S-209\"", "\"hall\": \"Other school hall\"", "D-18")]
    [InlineData("\"size\": 25", "\"size\": 28", "HC-004")]                                     // S-207 has 27 seats
    [InlineData("\"label\": \"T Arabic\"", "\"label\": \"T SCI\"", "already an SCI course")]
    [InlineData("\"mode\": \"Proposed\"", "\"mode\": \"Agreed\"", "agreed time is needed")]
    [InlineData("\"plan\": 2026", "\"plan\": 2030", "D-12")]
    [InlineData("Sample data: Arabic", "Arabic", "Sample data")]
    public async Task A_file_that_breaks_a_rule_enters_nothing(string from, string to, string expected)
    {
        var state = await StateAsync();
        var text = FileText.Replace(from, to);
        Assert.NotEqual(FileText, text);
        var e = await Assert.ThrowsAsync<PlaceholderFileException>(() => EnterAsync(text));
        Assert.Contains(expected, e.Message);
        Assert.Equal(state, await StateAsync());
    }

    // ---- Summer (HC-027, D-65)

    /// <summary>The test term as a Summer term with a proposed Arabic section and Bootcamps 1 (agreed, in S-209) and 2 (proposed).</summary>
    private async Task<PlaceholderFile> SummerAsync()
    {
        await using (var db = database.CreateContext())
        {
            await db.Terms.ExecuteUpdateAsync(s => s.SetProperty(t => t.Kind, TermKind.Summer));
            await db.Instructors.ExecuteUpdateAsync(s => s.SetProperty(i => i.AvailableInSummer, true));
        }
        var file = PlaceholderFile.Parse(FileText);
        var camp = file.Placeholders[2];
        var agreed = camp.Sections[0].Agreed! with { Days = "MON/THU+SAT" };
        return file with
        {
            Placeholders =
            [
                file.Placeholders[1], camp with { Sections = [camp.Sections[0] with { Agreed = agreed }] },
                camp with { Label = "T Camp 2", Codes = [], Mode = PlaceholderMode.Proposed, Sections = [new PlaceholderSection(1)] },
            ],
        };
    }

    [DbFact]
    public async Task HC_027_the_Summer_file_gives_the_Bootcamp_patterns_to_Bootcamp_only()
    {
        var file = await SummerAsync();
        Assert.DoesNotContain((await InstanceAsync()).Patterns, p => p.IsBootcamp);      // nothing changes without a Bootcamp
        async Task RefusedAsync(string days, int placeholder, int? session, string rule)
        {
            var wrong = file.Placeholders[placeholder] with
            {
                Mode = PlaceholderMode.Agreed, Sections = [file.Placeholders[1].Sections[0] with { Hall = null, Agreed = new PlaceholderTime(days, 4) { SessionSlot = session } }],
            };
            var e = await Assert.ThrowsAsync<PlaceholderFileException>(() => EnterAsync(termId, file with { Placeholders = [wrong] }));
            Assert.Contains(rule, e.Message);
        }
        await RefusedAsync("SUN/WED+TUE", 0, null, "only for Bootcamp (HC-027)");
        await RefusedAsync("THU/SAT", 1, 1, "(HC-027)");
        await RefusedAsync("SUN/WED", 0, null, "HC-012");                                   // a Fall pattern

        Assert.Empty((await EnterAsync(termId, file)).Issues);
        var i = await InstanceAsync();
        Assert.Equal(["SUN/MON/TUE/WED", "MON/WED", "THU/SAT", "SUN/WED+TUE", "MON/THU+SAT"], i.Patterns.Where(p => p.Allowed).Select(p => p.Code));
        var camps = i.Patterns.Where(p => p.IsBootcamp).Select(p => p.Id).ToHashSet();
        Assert.All(Domains.Build(i), d => Assert.All(d.Times, t => Assert.Equal(d.Course.IsBootcamp, camps.Contains(t.PatternId))));
    }

    [DbTheory]
    [InlineData("CpSat")]
    [InlineData("Genetic")]
    public async Task HC_027_a_Summer_Bootcamp_is_solved_moved_and_exported(string engine)
    {
        Assert.Empty((await EnterAsync(termId, await SummerAsync())).Issues);
        var admin = As("Admin");
        var versionId = await SolveAsync(admin, new { termId, engine, timeLimitSeconds = 6, workers = 4 });
        var (camp, proposed, arabic, sci) = (await SectionAsync("T Camp"), await SectionAsync("T Camp 2"), await SectionAsync("T Arabic"), await SectionAsync("T SCI"));
        var rows = await RowsAsync(admin, versionId);
        Assert.Equal((8, 4, 6), (rows[camp].GetProperty("dayPatternId").GetInt32(), rows[camp].GetProperty("startSlot").GetInt32(), rows[camp].GetProperty("sessionSlot").GetInt32()));
        Assert.InRange(rows[proposed].GetProperty("dayPatternId").GetInt32(), 7, 8);
        Assert.All(rows.Where(r => r.Key != camp && r.Key != proposed), r => Assert.InRange(r.Value.GetProperty("dayPatternId").GetInt32(), 4, 6));
        Assert.True((await admin.GetFromJsonAsync<JsonElement>($"/api/versions/{versionId}/acceptance")).GetProperty("a1HardViolations").GetInt32() == 0);

        string Url(int section) => $"/api/versions/{versionId}/assignments/{section}";
        await ReadAsync(await admin.PutAsJsonAsync(Url(proposed), Move(8, 1, session: 2)));
        await ReadAsync(await admin.PutAsJsonAsync(Url(proposed), Move(7, 1, session: 2)));
        await RefusedAsync(await admin.PutAsJsonAsync(Url(proposed), Move(4, 1, session: 2)), "HC-027");
        await RefusedAsync(await admin.PutAsJsonAsync(Url(arabic), Move(7, 1)), "HC-012");
        await RefusedAsync(await admin.PutAsJsonAsync(Url(sci), Move(8, 1, hall: 1)), "HC-012");

        // Sheet Main: MON and THU are in two different Summer blocks, and the session on SAT in the block of THU.
        await using var db = database.CreateContext();
        var data = (await new TimetableExporter(db).LoadAsync(versionId, DateTimeOffset.UtcNow))!;
        Assert.Equal(["SUN/MON/TUE/WED", "MON/WED", "THU/SAT"], data.Patterns);
        using var wb = TimetableWorkbook.Build(data);
        List<string> Texts(string sheet) => wb.Worksheet(sheet).CellsUsed().Where(c => c.Value.IsText).Select(c => c.GetText()).ToList();
        Assert.Equal((2, 2, 1), (Texts("Main").Count(t => t == "T Camp 1 (MON)"), Texts("Main").Count(t => t == "T Camp 1 (THU)"), Texts("Main").Count(t => t == "T Camp 1 (SAT)")));
        Assert.Contains("13:00-16:00, SAT 16:00-17:30", Texts("Sections"));
    }

    /// <summary>
    /// D-65 in the manual move: the preview counts SC-014 for a proposed time, also after it was locked. The agreed Bootcamp with
    /// its session at 16:00 is never among the sections that use the slot.
    /// </summary>
    [DbFact]
    public async Task SC_014_the_move_preview_counts_a_proposed_time_and_not_an_agreed_one()
    {
        await EnterAsync();
        var admin = As("Admin");
        var versionId = await SolveAsync(admin, new { termId, engine = "Genetic", timeLimitSeconds = 4, workers = 4 });
        var (arabic, camp) = (await SectionAsync("T Arabic"), await SectionAsync("T Camp"));
        var url = $"/api/versions/{versionId}/assignments/{arabic}";
        List<int> Overflow(JsonElement evaluation) => evaluation.GetProperty("softViolations").EnumerateArray()
            .Where(v => v.GetProperty("ruleId").GetString() == "SC-014").SelectMany(v => v.GetProperty("sectionIds").EnumerateArray().Select(s => s.GetInt32())).ToList();

        await ReadAsync(await admin.PutAsJsonAsync(url, Move(MonThu, 5)));
        var preview = await ReadAsync(await admin.PostAsJsonAsync(url + "/validate", Move(MonThu, 6)));
        Assert.Contains(arabic, Overflow(preview.GetProperty("after")));
        Assert.Equal(200, preview.GetProperty("softPenaltyChange").GetInt64());
        await ReadAsync(await admin.PutAsJsonAsync(url, Move(MonThu, 6, lockTime: true)));
        var saved = Overflow(await admin.GetFromJsonAsync<JsonElement>($"/api/versions/{versionId}/evaluation"));
        Assert.Contains(arabic, saved);
        Assert.DoesNotContain(camp, saved);
    }

    [DbFact]
    public async Task D_43_the_command_refuses_sample_data_and_enters_the_documented_example_only_on_request()
    {
        var root = new FileInfo(SourceData.Workbook(SourceData.Fall2026)).Directory!.Parent!.Parent!.FullName;
        var sample = Path.Combine(root, "htu-timetabling-api", "docs", "placeholders.sample.json");
        async Task<(int Code, string Text)> RunAsync(params string[] args)
        {
            var output = new StringWriter();
            return (await PlaceholdersCommand.RunAsync(factory!.Services, args, output), output.ToString());
        }
        var state = await StateAsync();
        var refused = await RunAsync(TermName, sample);
        Assert.Equal(2, refused.Code);
        Assert.Contains("sample data", refused.Text);
        Assert.Equal(2, (await RunAsync("Fall 1999/00", sample, "--allow-sample")).Code);
        Assert.Equal(2, (await RunAsync(TermName, sample, "--allow-samples")).Code);
        Assert.Equal(2, (await RunAsync(TermName, "missing.json")).Code);
        Assert.Equal(state, await StateAsync());

        var entered = await RunAsync(TermName, sample, "--allow-sample");
        Assert.True(entered.Code == 0, entered.Text);
        Assert.Contains("Placeholder sections added: 5", entered.Text);
        Assert.Contains("nothing to add", (await RunAsync(TermName, sample, "--allow-sample")).Text);
        await using var db = database.CreateContext();
        Assert.All(await db.CourseGroups.Where(g => g.IsPlaceholder).ToListAsync(), g => Assert.StartsWith("Sample data", g.Title));
    }

    [DbFact]
    public async Task Two_agreed_placeholders_in_one_hall_are_reported_at_once()
    {
        // The Camp session (TUE, slot 6) and an English section in the same hall.
        var text = FileText.Replace("\"hall\": \"S207\", \"agreed\": { \"days\": \"MON/THU\", \"slot\": 4 }", "\"hall\": \"S-209\", \"agreed\": { \"days\": \"SAT/TUE\", \"slot\": 6 }");
        var issue = Assert.Single((await EnterAsync(text)).Issues);
        Assert.Equal("Hall used twice (HC-002)", issue.Kind);
        Assert.Contains("Tue, slot 6", issue.Item);
    }

    // ---- solving, versions, moves, workflow, export, views

    [DbTheory]
    [InlineData("CpSat")]
    [InlineData("Genetic")]
    public async Task From_the_run_to_the_published_timetable(string engine)
    {
        await EnterAsync();
        var admin = As("Admin");
        var versionId = await SolveAsync(admin, new { termId, engine, timeLimitSeconds = 6, workers = 4 });
        var camp = await SectionAsync("T Camp");
        var arabic = await SectionAsync("T Arabic");

        // The saved version: 7 sections, agreed times kept, nobody assigned, no hard violation, and only SCI counts for A3–A5.
        var rows = await RowsAsync(admin, versionId);
        Assert.Equal(7, rows.Count);
        Assert.Equal((CampSunWed, 4, 2, 6, 3), (rows[camp].GetProperty("dayPatternId").GetInt32(), rows[camp].GetProperty("startSlot").GetInt32(),
            rows[camp].GetProperty("length").GetInt32(), rows[camp].GetProperty("sessionSlot").GetInt32(), rows[camp].GetProperty("hallId").GetInt32()));
        Assert.Equal(4, rows.Values.Count(r => r.GetProperty("isPlaceholder").GetBoolean()));
        Assert.All(rows.Values, r => Assert.Null(r.GetProperty(r.GetProperty("isPlaceholder").GetBoolean() ? "instructorId" : "sessionSlot").Deserialize<int?>()));
        var acceptance = await admin.GetFromJsonAsync<JsonElement>($"/api/versions/{versionId}/acceptance");
        Assert.Equal((0, 0, 0), (acceptance.GetProperty("a1HardViolations").GetInt32(), acceptance.GetProperty("a2DoubleBookings").GetInt32(),
            acceptance.GetProperty("a5Unassigned").GetInt32()));

        // Copy, then move: the copy keeps the session slot.
        var copy = (await ReadAsync(await admin.PostAsJsonAsync($"/api/versions/{versionId}/copy", new { }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(6, (await RowsAsync(admin, copy))[camp].GetProperty("sessionSlot").GetInt32());
        string Url(int section) => $"/api/versions/{copy}/assignments/{section}";
        await ReadAsync(await admin.PutAsJsonAsync(Url(camp), Move(CampSunWed, 4, hall: 3, session: 6)));                        // unchanged
        await RefusedAsync(await admin.PutAsJsonAsync(Url(camp), Move(CampSunWed, 4, hall: 3, session: 5)), "HC-014");       // agreed
        await RefusedAsync(await admin.PutAsJsonAsync(Url(arabic), Move(CampSunWed, 1)), "HC-012");                           // Bootcamp only
        await RefusedAsync(await admin.PutAsJsonAsync(Url(arabic), Move(SunWed, 1, session: 1)), "HC-027");
        await RefusedAsync(await admin.PutAsJsonAsync(Url(arabic), Move(SunWed, 1, instructor: instructorId)), "HC-029");
        await RefusedAsync(await admin.PutAsJsonAsync(Url(arabic), Move(SunWed, 1, hall: 1)), "HC-029");
        await RefusedAsync(await admin.PutAsJsonAsync(Url(await SectionAsync("T SCI")), Move(SunWed, 1, hall: 1, session: 1)), "HC-027");

        // A proposed time is moved and locked (D-27); re-optimising keeps it.
        var slot = rows[arabic].GetProperty("startSlot").GetInt32() % 6 + 1;
        var pattern = rows[arabic].GetProperty("dayPatternId").GetInt32();
        Assert.True((await ReadAsync(await admin.PutAsJsonAsync(Url(arabic), Move(pattern, slot, lockTime: true)))).GetProperty("saved").GetBoolean());
        var again = await SolveAsync(admin, new { termId, engine, timeLimitSeconds = 6, workers = 4, baseVersionId = copy });
        var after = await RowsAsync(admin, again);
        Assert.Equal((pattern, slot, true), (after[arabic].GetProperty("dayPatternId").GetInt32(), after[arabic].GetProperty("startSlot").GetInt32(),
            after[arabic].GetProperty("lockTime").GetBoolean()));
        Assert.Equal(6, after[camp].GetProperty("sessionSlot").GetInt32());

        // Workflow: no placeholder is listed as unassigned (D-51, FR-058); published, students see the courses of their group (D-62).
        var submitted = await ReadAsync(await admin.PostAsJsonAsync($"/api/versions/{again}/submit", new { }));
        Assert.Empty(submitted.GetProperty("unassignedSections").EnumerateArray());
        await ReadAsync(await As("Dean").PostAsJsonAsync($"/api/versions/{again}/approve", new { }));
        await ReadAsync(await admin.PostAsJsonAsync($"/api/versions/{again}/publish", new { }));
        var student = As("Student");
        var group = Assert.Single((await student.GetFromJsonAsync<JsonElement>($"/api/terms/{termId}/published-groups")).EnumerateArray());
        Assert.Equal(["T Arabic", "T Camp", "T English", "T SCI"], group.GetProperty("courses").EnumerateArray().Select(c => c.GetProperty("label").GetString()));
        Assert.Equal(6, (await RowsAsync(student, again))[camp].GetProperty("sessionSlot").GetInt32());
    }

    [DbFact]
    public async Task SC_013_change_counts_and_locks_include_the_session()
    {
        await EnterAsync();
        var camp = await SectionAsync("T Camp");
        await using var db = database.CreateContext();
        TimetableVersion Version(int session) => new()
        {
            Id = Guid.NewGuid(), TermId = termId, Name = $"Sample {session}", Origin = VersionOrigin.Manual, CreatedAt = DateTimeOffset.UtcNow,
            Assignments = [new() { SectionId = camp, DayPatternId = CampSunWed, StartSlot = 4, SessionSlot = session, HallId = 3, LockTime = true }],
        };
        var (a, b) = (Version(6), Version(5));
        db.AddRange(a, b);
        await db.SaveChangesAsync();
        var builder = new ProblemInstanceBuilder(db);
        Assert.Equal(new ChangeCounts(1, 0, 0), ChangeCounts.Between(await builder.LoadVersionAsync(a.Id), await builder.LoadVersionAsync(b.Id), new HashSet<int>()));
        Assert.Equal(new StartOption(CampSunWed, 4, 5), (await builder.LoadLocksAsync(b.Id))[camp].StartOption);
    }

    [DbFact]
    public async Task Export_shows_placeholders_with_a_hall_in_Main_and_all_of_them_by_program()
    {
        await EnterAsync();
        var versionId = await SolveAsync(As("Admin"), new { termId, engine = "Genetic", timeLimitSeconds = 4, workers = 4 });
        await using var db = database.CreateContext();
        var data = (await new TimetableExporter(db).LoadAsync(versionId, DateTimeOffset.UtcNow))!;
        Assert.Equal(["SUN/WED", "MON/THU", "SAT/TUE"], data.Patterns);               // no blocks for the Bootcamp patterns
        using var wb = TimetableWorkbook.Build(data);
        List<string> Texts(string sheet) => wb.Worksheet(sheet).CellsUsed().Where(c => c.Value.IsText).Select(c => c.GetText()).ToList();

        var main = wb.Worksheet("Main");
        (int Row, int Col) At(string text) => main.CellsUsed().Where(c => c.Value.IsText && c.GetText() == text)
            .Select(c => (c.Address.RowNumber, c.Address.ColumnNumber)).Min();
        Assert.Equal(2, Texts("Main").Count(t => t == "T Camp 1"));                   // both slots of the block
        Assert.Equal((At("SUN/WED").Row, "S-209", 9), (At("SUN/WED").Row, main.Cell(At("T Camp 1").Row, 2).GetText(), At("T Camp 1").Col));   // slot 4
        Assert.True(At("T Camp 1").Row < At("MON/THU").Row);
        Assert.Equal(("S-209", 13), (main.Cell(At("T Camp 1 (TUE)").Row, 2).GetText(), At("T Camp 1 (TUE)").Col));                            // slot 6
        Assert.True(At("T Camp 1 (TUE)").Row > At("SAT/TUE").Row);
        Assert.Contains("T English 2", Texts("Main"));
        Assert.DoesNotContain("T English 1", Texts("Main"));                          // no SCI hall
        Assert.DoesNotContain("T Arabic 1", Texts("Main"));

        Assert.Contains("13:00-16:00, TUE 16:00-17:30", Texts("Sections"));
        Assert.Equal(4, Texts("Sections").Count(t => t == TimetableWorkbook.OtherSchool));
        Assert.Equal(4, Texts("Programs").Count(t => t == TimetableWorkbook.OtherSchool));
        Assert.DoesNotContain(Texts("Instructors"), t => t.StartsWith("T Camp", StringComparison.Ordinal) || t == TimetableWorkbook.OtherSchool);
    }

    [DbFact]
    public async Task The_management_endpoints_know_placeholders()
    {
        var admin = As("Admin");
        async Task<List<string?>> Patterns() => (await admin.GetFromJsonAsync<JsonElement>("/api/time-grid")).GetProperty("dayPatterns").EnumerateArray()
            .Select(p => p.GetProperty("code").GetString()).ToList();
        Assert.Equal(6, (await Patterns()).Count);
        await EnterAsync();
        Assert.Equal(["SUN/WED+TUE", "MON/THU+SAT"], (await Patterns())[6..]);

        // FR-050: no SCI instructor is missing for them.
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>($"/api/offerings/{termId}/without-instructors")).GetProperty("courses").EnumerateArray());
        var offered = (await admin.GetFromJsonAsync<JsonElement>($"/api/offerings/{termId}")).EnumerateArray().ToDictionary(o => o.GetProperty("label").GetString()!);
        Assert.Equal(6, offered["T Camp"].GetProperty("sections")[0].GetProperty("placeholder").GetProperty("sessionSlot").GetInt32());
        Assert.Equal(JsonValueKind.Null, offered["T SCI"].GetProperty("sections")[0].GetProperty("placeholder").ValueKind);
        Assert.False(offered["T SCI"].GetProperty("isPlaceholder").GetBoolean());

        // HC-011 is SCI's limit: 40 students are fine without a hall, but not in a hall of 27 (HC-004).
        await ReadAsync(await admin.PutAsJsonAsync($"/api/sections/{await SectionAsync("T English")}", new { planningSize = 40, capacityOverride = 0 }));
        Assert.Contains("HC-004", (await ReadAsync(await admin.PutAsJsonAsync($"/api/sections/{await SectionAsync("T English", 2)}",
            new { planningSize = 40, capacityOverride = 0 }), HttpStatusCode.UnprocessableEntity)).ToString());

        static object Group(bool pc = false, int slots = 2) => new
        {
            title = "Sample data: Bootcamp", pearson = "None", needsComputers = pc, isOnline = false, meetingSlots = slots,
            codes = new[] { "T-3" }, fixedHallIds = Array.Empty<int>(),
        };
        var camp = $"/api/course-groups/{await CourseAsync("T Camp")}";
        Assert.Contains("HC-029", (await ReadAsync(await admin.PutAsJsonAsync(camp, Group(pc: true)), HttpStatusCode.UnprocessableEntity)).ToString());
        Assert.Contains("HC-027", (await ReadAsync(await admin.PutAsJsonAsync(camp, Group(slots: 1)), HttpStatusCode.UnprocessableEntity)).ToString());
        Assert.True((await ReadAsync(await admin.PutAsJsonAsync(camp, Group()))).GetProperty("isBootcamp").GetBoolean());
        await ReadAsync(await admin.PostAsJsonAsync($"/api/instructors/{instructorId}/eligibility", new { courseGroupId = await CourseAsync("T Camp"), termId }), HttpStatusCode.BadRequest);
    }

    /// <summary>FR-050, D-09: next year starts with the same placeholder sections, but without last year's agreed times and halls.</summary>
    [DbFact]
    public async Task A_new_term_copies_the_sections_but_not_the_agreed_times()
    {
        await EnterAsync();
        var admin = As("Admin");
        var next = (await ReadAsync(await admin.PostAsJsonAsync("/api/terms", new { kind = "Fall", academicYearStart = 2027 }), HttpStatusCode.Created)).GetProperty("id").GetInt32();

        // English is entered before pre-filling: kept, and not in the way.
        var file = PlaceholderFile.Parse(FileText);
        await EnterAsync(next, file with { Placeholders = [file.Placeholders[0]] });
        var result = await ReadAsync(await admin.PostAsync($"/api/terms/{next}/prefill-offering", null));
        Assert.Equal([("T Arabic", true), ("T Camp", true), ("T SCI", false)],
            result.GetProperty("courses").EnumerateArray().Select(c => (c.GetProperty("label").GetString()!, c.GetProperty("isPlaceholder").GetBoolean())));
        await AssertEventsAsync(next, 2);      // only the two English sections entered for this term
        await AssertEventsAsync(termId, 3);
        await ReadAsync(await admin.PostAsync($"/api/terms/{next}/prefill-offering", null), HttpStatusCode.Conflict);

        async Task AssertEventsAsync(int term, int expected)
        {
            await using var db = database.CreateContext();
            Assert.Equal(expected, await db.Offerings.Where(o => o.TermId == term).SelectMany(o => o.Sections).CountAsync(s => s.Placeholder != null));
        }
    }

    /// <summary>D-52: the university import neither removes placeholders nor takes them for SCI courses.</summary>
    [DbFact]
    public async Task Importing_the_source_data_keeps_the_placeholders()
    {
        await database.ResetAsync();
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!;
        var importer = new SourceDataImporter(database.CreateContext);
        await using (var db = database.CreateContext())
        {
            var term = new Term { Name = TermName, Kind = TermKind.Fall, AcademicYearStart = 2026 };   // created before the import
            db.Add(term);
            await db.SaveChangesAsync();
            termId = term.Id;
        }
        await EnterAsync();
        for (var round = 1; round <= 2; round++)
        {
            await importer.ImportAsync(dir);
            var i = await InstanceAsync();
            var other = i.Courses.Where(c => c.IsPlaceholder).Select(c => c.Id).ToHashSet();
            Assert.Equal((3, 4, 149), (other.Count, i.Sections.Count(s => other.Contains(s.CourseId)), i.Sections.Count(s => !other.Contains(s.CourseId))));
            Assert.Equal(3, i.Sections.Count(s => s.AgreedTime is not null));
            var y1 = i.ClashGroups.Single(g => g.Name == "2026-CS-Y1").CourseIds;
            Assert.Equal(3, y1.Count(other.Contains));
            Assert.True(y1.Count > 3);
        }

        // The imported manual draft has no placeholders: they are reported as not scheduled (HC-008), and no other measure changes.
        await using var check = database.CreateContext();
        var draft = await check.TimetableVersions.SingleAsync(v => v.TermId == termId);
        var builder = new ProblemInstanceBuilder(check);
        var instance = await builder.BuildAsync(termId);
        var timetable = await builder.LoadVersionAsync(draft.Id);
        var m = AcceptanceMeasures.From(instance, timetable, Evaluator.Default().Evaluate(instance, timetable));
        Assert.Equal(4, m.HardByRule["HC-008"]);
        Assert.Equal((16, 4, 7, 31, 24_370L), (m.HardTotal, m.DoubleBookings, m.SaturdayBreaches, m.Unassigned, m.SoftPenalty));
    }
}
