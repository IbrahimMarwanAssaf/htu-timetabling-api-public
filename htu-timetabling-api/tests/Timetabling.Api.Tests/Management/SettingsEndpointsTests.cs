using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver.Evaluation;

namespace Timetabling.Api.Tests.Management;

/// <summary>
/// Settings of D-83 (FR-010, FR-015, FR-016, FR-018) on sample data: rights, validation, the 409 with the affected
/// versions, and what a confirmed change does to the evaluation. Each test starts from an empty database.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SettingsEndpointsTests(TestDatabase database) : IAsyncLifetime
{
    private const int SunWed = 1, MonThu = 2, MonWedSummer = 5, BootcampSunWed = 7;
    private static readonly string[] Ranks = Enum.GetNames<Rank>();
    private TestApiFactory? factory;
    private HttpClient admin = null!;
    private int fallId, a, b, block, placeholder, unused, sectionA;
    private Guid fallVersion, oldVersion;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (factory is null) return;
        await factory.DisposeAsync();
        await database.ResetAsync();
    }

    /// <summary>
    /// Fall 2026/27 (year 1 on the 2026 plan) and Fall 2025/26 (every year on the 2022 plan), each with one version. A is a
    /// Pearson course, B and Block are not; Block meets for two slots. A and B are both in year 1 of the 2026 CS plan.
    /// </summary>
    private async Task StartAsync()
    {
        await database.ResetAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        factory = new TestApiFactory();
        admin = factory.CreateClient();

        await using var db = database.CreateContext();
        var fall = new Term { Name = "Fall 2026/27", Kind = TermKind.Fall, AcademicYearStart = 2026 };
        var old = new Term { Name = "Fall 2025/26", Kind = TermKind.Fall, AcademicYearStart = 2025 };
        CourseGroup Course(string label, PearsonLevel level = PearsonLevel.None) => new() { Label = label, Title = $"Sample {label}", Pearson = level, SectionLimit = level == PearsonLevel.None ? 24 : 22 };
        var (ca, cb, cc, cp, cu) = (Course("A", PearsonLevel.HNC), Course("B"), Course("Block"), Course("Other school"), Course("Unused"));
        cc.MeetingSlots = 2;
        cp.IsPlaceholder = true;
        var lecturer = new Instructor { Name = "Sample lecturer", Rank = Rank.Lecturer };
        var own = new Instructor { Name = "Sample professor", Rank = Rank.Professor, MaxSectionsOverride = 5, MaxSubjectsOverride = 5 };
        db.AddRange(fall, old, ca, cb, cc, cp, cu, lecturer, own,
            new ClashGroup { Name = "2026-CS-Y1", Program = StudyProgram.CS, Plan = PlanVersion.Plan2026, YearLevel = 1, Courses = [ca, cb, cp] });
        await db.SaveChangesAsync();
        db.PlanCourses.AddRange(new[] { ca, cb }.Select(c => new PlanCourse
            { Plan = PlanVersion.Plan2026, Program = StudyProgram.CS, YearLevel = 1, Semester = "Y1-S1", CourseGroupId = c.Id }));

        TimetableVersion Version(Term term, string name, VersionStatus status, Instructor who, params (CourseGroup Course, int Slot)[] sections)
        {
            var version = new TimetableVersion { Id = Guid.NewGuid(), TermId = term.Id, Name = name, Status = status, Origin = VersionOrigin.Manual, CreatedAt = DateTimeOffset.UtcNow };
            foreach (var (course, slot) in sections)
            {
                var section = new Section { Number = 1 };
                db.Add(new Offering { TermId = term.Id, CourseGroupId = course.Id, Sections = [section] });
                version.Assignments.Add(new Assignment { Section = section, DayPatternId = SunWed, StartSlot = slot, HallId = 9, InstructorId = who.Id });
            }
            db.Add(version);
            return version;
        }
        var v1 = Version(fall, "Sample fall", VersionStatus.Published, lecturer, (ca, 1), (cb, 2), (cc, 5));
        var v2 = Version(old, "Sample old", VersionStatus.Superseded, own, (cb, 1));
        await db.SaveChangesAsync();
        (fallId, a, b, block, placeholder, unused) = (fall.Id, ca.Id, cb.Id, cc.Id, cp.Id, cu.Id);
        (fallVersion, oldVersion, sectionA) = (v1.Id, v2.Id, v1.Assignments[0].SectionId);
    }

    // ---------- Helpers ----------

    private static object Limits(int pearson = 22, int other = 24, (string Rank, int Sections, int Subjects)? change = null, bool? confirm = null)
    {
        var start = new Dictionary<string, (int, int)>
        {
            ["Professor"] = (3, 2), ["AssociateProfessor"] = (4, 2), ["AssistantProfessor"] = (4, 2), ["ProfessorOfPractice"] = (3, 3),
            ["Lecturer"] = (5, 3), ["Instructor"] = (5, 3), ["AssistantInstructor"] = (5, 3),
        };
        if (change is { } c) start[c.Rank] = (c.Sections, c.Subjects);
        return new
        {
            ranks = Ranks.Select(r => new { rank = r, maxSections = start[r].Item1, maxSubjects = start[r].Item2 }),
            sectionLimits = new { pearson, other }, confirm = confirm ?? false,
        };
    }

    private static object Slots(int overflow = 6, bool confirm = false, params (int Index, string Start, string End)[] changes)
    {
        string[] starts = ["08:30", "10:00", "11:30", "13:00", "14:30", "16:00", "17:30"];
        return new
        {
            slots = Enumerable.Range(1, 6).Select(i =>
            {
                var c = changes.FirstOrDefault(x => x.Index == i);
                return new { index = i, start = c.Start ?? starts[i - 1], end = c.End ?? starts[i], isOverflow = i == overflow };
            }),
            confirm,
        };
    }

    private static object Pattern(string code, string days, bool fall = true, bool summer = false) => new { code, days, forFallSpring = fall, forSummer = summer };

    private static object Plan(int course, int year = 1, string? semester = null, bool elective = false, bool confirm = false, string plan = "Plan2026", string program = "CS") =>
        new { plan, program, yearLevel = year, semester = semester ?? $"Y{year}-S2", isElective = elective, courseGroupId = course, confirm };

    private static object Group(string name, int[] courses, int year = 1, bool confirm = false, string plan = "Plan2026") =>
        new { name, program = "CS", plan, yearLevel = year, courseGroupIds = courses, confirm };

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage r, HttpStatusCode expected)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == expected, $"{r.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private static async Task AffectedAsync(HttpResponseMessage r, params Guid[] versions)
    {
        var body = await JsonAsync(r, HttpStatusCode.Conflict);
        var listed = body.GetProperty("affectedVersions").EnumerateArray().ToList();
        Assert.Equal(versions.Order(), listed.Select(v => v.GetProperty("id").GetGuid()).Order());
        Assert.All(listed, v => Assert.False(string.IsNullOrEmpty(v.GetProperty("name").GetString()) || string.IsNullOrEmpty(v.GetProperty("status").GetString())));
    }

    /// <summary>A plain conflict: nothing to confirm.</summary>
    private static async Task RefusedAsync(HttpResponseMessage r, string part)
    {
        var body = await JsonAsync(r, HttpStatusCode.Conflict);
        Assert.False(body.TryGetProperty("affectedVersions", out _));
        Assert.Contains(part, body.GetProperty("detail").GetString());
    }

    private static async Task RuleAsync(HttpResponseMessage r, string rule) =>
        Assert.Equal(rule, (await JsonAsync(r, HttpStatusCode.UnprocessableEntity)).GetProperty("ruleId").GetString());

    private async Task<EvaluationResult> EvaluateAsync(Guid version)
    {
        await using var db = database.CreateContext();
        var builder = new ProblemInstanceBuilder(db);
        var term = await db.TimetableVersions.Where(v => v.Id == version).Select(v => v.TermId).SingleAsync();
        return Evaluator.Default().Evaluate(await builder.BuildAsync(term), await builder.LoadVersionAsync(version));
    }

    private static int Units(EvaluationResult r, string rule) => r.SoftScores.Single(s => s.RuleId == rule).Units;

    // ---------- Rights ----------

    [DbFact]
    public async Task The_Dean_reads_and_only_the_administrator_writes()
    {
        await StartAsync();
        var dean = factory!.CreateClient();
        dean.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, "Dean");
        var student = factory.CreateClient();
        student.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, "Student");
        foreach (var url in new[] { "limits", "plans", "programs" })
        {
            Assert.Equal(HttpStatusCode.OK, (await dean.GetAsync($"/api/settings/{url}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync($"/api/settings/{url}")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await dean.PutAsJsonAsync("/api/settings/limits", Limits(confirm: true))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dean.PutAsJsonAsync("/api/settings/time-slots", Slots())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dean.PostAsJsonAsync("/api/settings/day-patterns", Pattern("MON/WED F", "Mon, Wed"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dean.PostAsJsonAsync("/api/settings/plans", Plan(unused))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dean.PutAsJsonAsync("/api/settings/programs/CS", new { name = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dean.PostAsJsonAsync("/api/clash-groups", Group("Extra", [a, b]))).StatusCode);
    }

    // ---------- Limits (FR-018) ----------

    [DbFact]
    public async Task Section_limits_change_the_courses_after_confirmation()
    {
        await StartAsync();
        var start = await admin.GetFromJsonAsync<JsonElement>("/api/settings/limits");
        Assert.Equal((22, 24), (start.GetProperty("sectionLimits").GetProperty("pearson").GetInt32(), start.GetProperty("sectionLimits").GetProperty("other").GetInt32()));
        Assert.Equal(Ranks, start.GetProperty("ranks").EnumerateArray().Select(r => r.GetProperty("rank").GetString()));

        await JsonAsync(await admin.PutAsJsonAsync("/api/settings/limits", Limits()), HttpStatusCode.OK);                      // the same values affect nothing
        await AffectedAsync(await admin.PutAsJsonAsync("/api/settings/limits", Limits(pearson: 20)), fallVersion);              // only A is a Pearson course
        await AffectedAsync(await admin.PutAsJsonAsync("/api/settings/limits", Limits(other: 25)), fallVersion, oldVersion);
        Assert.Equal(22, (await admin.GetFromJsonAsync<JsonElement>("/api/settings/limits")).GetProperty("sectionLimits").GetProperty("pearson").GetInt32());

        var saved = await JsonAsync(await admin.PutAsJsonAsync("/api/settings/limits", Limits(20, 25, confirm: true)), HttpStatusCode.OK);
        Assert.Equal(20, saved.GetProperty("sectionLimits").GetProperty("pearson").GetInt32());
        await using (var db = database.CreateContext())
            Assert.All(await db.CourseGroups.ToListAsync(), c => Assert.Equal(c.Pearson == PearsonLevel.None ? 25 : 20, c.SectionLimit));

        // The course screen takes the stored limit too (D-20): B becomes a Pearson course.
        var course = await JsonAsync(await admin.PutAsJsonAsync($"/api/course-groups/{b}", new
        {
            title = "Sample B", pearson = "HND", needsComputers = false, isOnline = false, meetingSlots = 1, codes = new[] { "X1" }, fixedHallIds = Array.Empty<int>(),
        }), HttpStatusCode.OK);
        Assert.Equal(20, course.GetProperty("sectionLimit").GetInt32());
    }

    [DbFact]
    public async Task A_lower_section_limit_must_not_leave_a_planned_section_too_large()
    {
        await StartAsync();
        await using (var db = database.CreateContext())
            await db.Sections.Where(s => s.Id == sectionA).ExecuteUpdateAsync(u => u.SetProperty(s => s.PlanningSize, 21).SetProperty(s => s.CapacityOverride, 1));
        await RuleAsync(await admin.PutAsJsonAsync("/api/settings/limits", Limits(pearson: 19, confirm: true)), "HC-011");
        await JsonAsync(await admin.PutAsJsonAsync("/api/settings/limits", Limits(pearson: 20, confirm: true)), HttpStatusCode.OK);   // 20 + 1 approved seat
    }

    [DbFact]
    public async Task Rank_limits_count_in_the_evaluation_and_a_personal_override_stays()
    {
        await StartAsync();
        Assert.DoesNotContain((await EvaluateAsync(fallVersion)).HardViolations, v => v.RuleId == "HC-010");
        await AffectedAsync(await admin.PutAsJsonAsync("/api/settings/limits", Limits(change: ("Lecturer", 2, 3))), fallVersion);
        await JsonAsync(await admin.PutAsJsonAsync("/api/settings/limits", Limits(change: ("Professor", 1, 1))), HttpStatusCode.OK);   // the only professor has own limits
        await JsonAsync(await admin.PutAsJsonAsync("/api/settings/limits", Limits(change: ("Lecturer", 2, 3), confirm: true)), HttpStatusCode.OK);
        Assert.Contains((await EvaluateAsync(fallVersion)).HardViolations, v => v.RuleId == "HC-010");

        await using (var db = database.CreateContext())
            await db.Instructors.Where(i => i.Rank == Rank.Lecturer).ExecuteUpdateAsync(u => u.SetProperty(i => i.MinSectionsOverride, 2));
        await RuleAsync(await admin.PutAsJsonAsync("/api/settings/limits", Limits(change: ("Lecturer", 1, 3), confirm: true)), "HC-010");
    }

    [DbFact]
    public async Task Incomplete_or_impossible_limits_are_refused()
    {
        await StartAsync();
        var body = JsonSerializer.SerializeToNode(Limits())!;
        body["ranks"]!.AsArray().RemoveAt(0);
        await JsonAsync(await admin.PutAsJsonAsync("/api/settings/limits", body), HttpStatusCode.BadRequest);
        body["ranks"]!.AsArray().Add(new JsonObject { ["rank"] = "Lecturer", ["maxSections"] = 1, ["maxSubjects"] = 1 });   // seven rows, one rank twice
        await JsonAsync(await admin.PutAsJsonAsync("/api/settings/limits", body), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PutAsJsonAsync("/api/settings/limits", Limits(pearson: 0)), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PutAsJsonAsync("/api/settings/limits", Limits(change: ("Lecturer", 0, 1))), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PutAsJsonAsync("/api/settings/limits", new { }), HttpStatusCode.BadRequest);
    }

    // ---------- Time slots (FR-015) ----------

    [DbFact]
    public async Task Slot_times_and_the_overflow_slot_change_after_confirmation()
    {
        await StartAsync();
        var before = await EvaluateAsync(fallVersion);
        Assert.Equal(1, Units(before, "SC-014"));   // Block covers slots 5 and 6
        Assert.Contains(before.SoftViolations, v => v.RuleId == "SC-014" && v.Message == "Block 1 uses the 16:00 slot");

        await JsonAsync(await admin.PutAsJsonAsync("/api/settings/time-slots", Slots(changes: (3, "11:35", "12:55"))), HttpStatusCode.OK);   // no version uses slot 3
        await AffectedAsync(await admin.PutAsJsonAsync("/api/settings/time-slots", Slots(changes: (1, "08:00", "09:30"))), fallVersion, oldVersion);
        await AffectedAsync(await admin.PutAsJsonAsync("/api/settings/time-slots", Slots(changes: [(3, "11:35", "12:55"), (6, "16:15", "17:45")])), fallVersion);   // the second slot of Block

        await JsonAsync(await admin.PutAsJsonAsync("/api/settings/time-slots", Slots(changes: (6, "16:15", "17:45"), confirm: true)), HttpStatusCode.OK);
        var later = await EvaluateAsync(fallVersion);
        Assert.Contains(later.SoftViolations, v => v.RuleId == "SC-014" && v.Message == "Block 1 uses the 16:15 slot");
        Assert.Equal(before.SoftPenalty, later.SoftPenalty);   // a time alone changes no score

        await AffectedAsync(await admin.PutAsJsonAsync("/api/settings/time-slots", Slots(overflow: 2, changes: (6, "16:15", "17:45"))), fallVersion);
        var saved = await JsonAsync(await admin.PutAsJsonAsync("/api/settings/time-slots", Slots(overflow: 2, confirm: true)), HttpStatusCode.OK);
        Assert.True(saved.GetProperty("slots")[1].GetProperty("isOverflow").GetBoolean());
        var moved = await EvaluateAsync(fallVersion);
        Assert.Equal("B 1 uses the 10:00 slot", Assert.Single(moved.SoftViolations, v => v.RuleId == "SC-014").Message);   // slots after it don't count
        var grid = await admin.GetFromJsonAsync<JsonElement>("/api/time-grid");
        Assert.Equal(2, grid.GetProperty("slots").EnumerateArray().Single(s => s.GetProperty("isOverflow").GetBoolean()).GetProperty("index").GetInt32());
    }

    [DbFact]
    public async Task Slots_must_stay_six_in_order_without_overlap_and_with_one_overflow_slot()
    {
        await StartAsync();
        foreach (var bad in new[]
                 {
                     Slots(changes: (2, "09:50", "11:30")), Slots(changes: (2, "11:00", "10:30")), Slots(changes: (2, "10:00", "10:00")),
                     Slots(changes: (2, "10h", "11:30")), Slots(changes: (2, "20:00", "21:00")), Slots(overflow: 0),
                 })
            await JsonAsync(await admin.PutAsJsonAsync("/api/settings/time-slots", bad), HttpStatusCode.BadRequest);
        var body = JsonSerializer.SerializeToNode(Slots())!;
        body["slots"]!.AsArray().RemoveAt(0);
        await JsonAsync(await admin.PutAsJsonAsync("/api/settings/time-slots", body), HttpStatusCode.BadRequest);
        body = JsonSerializer.SerializeToNode(Slots())!;
        body["slots"]![4]!["isOverflow"] = true;
        await JsonAsync(await admin.PutAsJsonAsync("/api/settings/time-slots", body), HttpStatusCode.BadRequest);
        body = JsonSerializer.SerializeToNode(Slots())!;
        body["slots"]![5]!["index"] = 7;
        await JsonAsync(await admin.PutAsJsonAsync("/api/settings/time-slots", body), HttpStatusCode.BadRequest);
    }

    // ---------- Day patterns (FR-015, HC-012) ----------

    [DbFact]
    public async Task A_new_pattern_can_be_used_edited_and_deleted_while_nothing_uses_it()
    {
        await StartAsync();
        var fingerprint = await FingerprintAsync();
        var created = await JsonAsync(await admin.PostAsJsonAsync("/api/settings/day-patterns", Pattern(" MON/WED F ", "Mon, Wed")), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetInt32();
        Assert.True(id > 8);
        Assert.Equal(("MON/WED F", "Mon, Wed"), (created.GetProperty("code").GetString(), created.GetProperty("days").GetString()));
        Assert.Contains((await admin.GetFromJsonAsync<JsonElement>("/api/time-grid")).GetProperty("dayPatterns").EnumerateArray(), p => p.GetProperty("id").GetInt32() == id);
        await using (var db = database.CreateContext())
            Assert.True((await new ProblemInstanceBuilder(db).BuildAsync(fallId)).Patterns.Single(p => p.Id == id).Allowed);

        await JsonAsync(await admin.PutAsJsonAsync($"/api/settings/day-patterns/{id}", Pattern("MON/TUE", "Mon, Tue")), HttpStatusCode.OK);
        // A manual move may use it (FR-036); from then on it is fixed.
        await using (var db = database.CreateContext()) await db.TimetableVersions.Where(v => v.Id == fallVersion).ExecuteUpdateAsync(u => u.SetProperty(v => v.Status, VersionStatus.Draft));
        await JsonAsync(await admin.PutAsJsonAsync($"/api/versions/{fallVersion}/assignments/{sectionA}", new { dayPatternId = id, startSlot = 1, hallId = 9, instructorId = (int?)null, lockTime = false, lockHall = false, lockInstructor = false }), HttpStatusCode.OK);
        Assert.DoesNotContain((await EvaluateAsync(fallVersion)).HardViolations, v => v.RuleId == "HC-012");
        await RefusedAsync(await admin.PutAsJsonAsync($"/api/settings/day-patterns/{id}", Pattern("MON/TUE", "Mon, Tue")), "used by 1 timetable version");
        await RefusedAsync(await admin.DeleteAsync($"/api/settings/day-patterns/{id}"), "used by 1 timetable version");
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/versions/{fallVersion}/export.xlsx")).StatusCode);   // the Excel file knows the new block

        await using (var db = database.CreateContext()) await db.Assignments.Where(x => x.DayPatternId == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.DayPatternId, SunWed));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/settings/day-patterns/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/settings/day-patterns/{id}")).StatusCode);
        Assert.Equal(fingerprint, await FingerprintAsync());   // back to the same problem
    }

    private async Task<string> FingerprintAsync()
    {
        await using var db = database.CreateContext();
        return RunInputs.DataFingerprint(await new ProblemInstanceBuilder(db).BuildAsync(fallId), null);
    }

    [DbFact]
    public async Task Patterns_in_use_Bootcamp_patterns_and_patterns_during_a_run_are_fixed()
    {
        await StartAsync();
        await RefusedAsync(await admin.DeleteAsync($"/api/settings/day-patterns/{SunWed}"), "used by 2 timetable versions");
        await RefusedAsync(await admin.DeleteAsync($"/api/settings/day-patterns/{BootcampSunWed}"), "Bootcamp");
        await RefusedAsync(await admin.PutAsJsonAsync($"/api/settings/day-patterns/{BootcampSunWed}", Pattern("X", "Mon, Tue")), "Bootcamp");

        await using (var db = database.CreateContext())
        {
            var section = new Section { Number = 1, Placeholder = new PlaceholderEvent { DayPatternId = MonThu, StartSlot = 1 } };
            db.Add(new Offering { TermId = fallId, CourseGroupId = placeholder, Sections = [section] });
            db.Add(new Run { Id = Guid.NewGuid(), TermId = fallId, Engine = RunEngine.CpSat, TimeLimitSeconds = 60, Workers = 1, Seed = 1, Status = RunStatus.Running, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }
        await RefusedAsync(await admin.DeleteAsync($"/api/settings/day-patterns/{MonThu}"), "another school");
        await RefusedAsync(await admin.DeleteAsync($"/api/settings/day-patterns/{MonWedSummer}"), "run");
        await using (var db = database.CreateContext()) await db.Runs.ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, RunStatus.Completed));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/settings/day-patterns/{MonWedSummer}")).StatusCode);

        // The database refuses it too: deleting a used pattern used to delete the sections on it.
        await using var direct = database.CreateContext();
        await Assert.ThrowsAnyAsync<Exception>(() => direct.DayPatterns.Where(p => p.Id == SunWed).ExecuteDeleteAsync());
    }

    [DbFact]
    public async Task Impossible_patterns_are_refused()
    {
        await StartAsync();
        const string url = "/api/settings/day-patterns";
        await JsonAsync(await admin.PostAsJsonAsync(url, Pattern("X", "None")), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PostAsJsonAsync(url, Pattern("X", "Fri")), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PostAsJsonAsync(url, new { code = "X", days = 65, forFallSpring = true, forSummer = false }), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PostAsJsonAsync(url, Pattern("X", "Mon, Tue", fall: false)), HttpStatusCode.BadRequest);
        await RuleAsync(await admin.PostAsJsonAsync(url, Pattern("X", "Mon")), "HC-012");
        await RuleAsync(await admin.PostAsJsonAsync(url, Pattern("X", "Mon, Tue, Wed", summer: true)), "HC-012");
        await RuleAsync(await admin.PostAsJsonAsync(url, Pattern("X", "Mon", fall: false, summer: true)), "HC-012");
        await RefusedAsync(await admin.PostAsJsonAsync(url, Pattern("sun/wed", "Mon, Tue")), "already exists");
        await RefusedAsync(await admin.PostAsJsonAsync(url, Pattern("X", "Wed, Sun")), "SUN/WED already has these days");
        await JsonAsync(await admin.PostAsJsonAsync(url, Pattern("SMT", "Sun, Mon, Tue", fall: false, summer: true)), HttpStatusCode.Created);
    }

    // ---------- Study plans (FR-016, D-44) ----------

    [DbFact]
    public async Task Editing_a_plan_regenerates_its_clash_groups_and_keeps_manual_ones_and_placeholders()
    {
        await StartAsync();
        var manual = await JsonAsync(await admin.PostAsJsonAsync("/api/clash-groups", Group("Extra", [a, unused], year: 4)), HttpStatusCode.Created);   // 2026 plan, year 4: no term yet
        Assert.True(manual.GetProperty("isManual").GetBoolean());

        await JsonAsync(await admin.PostAsJsonAsync("/api/settings/plans", Plan(unused)), HttpStatusCode.Created);    // no version has this course
        await AffectedAsync(await admin.PostAsJsonAsync("/api/settings/plans", Plan(block)), fallVersion);
        await JsonAsync(await admin.PostAsJsonAsync("/api/settings/plans", Plan(b, year: 2)), HttpStatusCode.Created);  // year 2 follows the 2022 plan in both terms (D-12)
        await AffectedAsync(await admin.PostAsJsonAsync("/api/settings/plans", Plan(b, year: 2, plan: "Plan2022")), fallVersion, oldVersion);

        var row = await JsonAsync(await admin.PostAsJsonAsync("/api/settings/plans", Plan(block, confirm: true)), HttpStatusCode.Created);
        Assert.Equal(("Block", "Sample Block"), (row.GetProperty("label").GetString(), row.GetProperty("title").GetString()));
        Assert.Equal([a, b, block, placeholder, unused], await GroupAsync("2026-CS-Y1"));
        Assert.Equal([a, unused], await GroupAsync("Extra"));

        // Another semester of the same year changes nothing for the students (D-44); another year does.
        var url = $"/api/settings/plans/{row.GetProperty("id").GetInt32()}";
        await JsonAsync(await admin.PutAsJsonAsync(url, Plan(block, semester: "Y1-S1")), HttpStatusCode.OK);
        await AffectedAsync(await admin.PutAsJsonAsync(url, Plan(block, semester: "Y1-S1", elective: true)), fallVersion);
        await AffectedAsync(await admin.PutAsJsonAsync(url, Plan(block, year: 3)), fallVersion);
        await JsonAsync(await admin.PutAsJsonAsync(url, Plan(block, year: 3, confirm: true)), HttpStatusCode.OK);
        Assert.Equal([a, b, placeholder, unused], await GroupAsync("2026-CS-Y1"));
        Assert.Equal([block], await GroupAsync("2026-CS-Y3"));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(url)).StatusCode);   // the 2026 plan has no year 3 yet
        Assert.Empty(await GroupAsync("2026-CS-Y3"));

        // The last SCI course gone: the group stays for its placeholder.
        var plans = (await admin.GetFromJsonAsync<JsonElement>("/api/settings/plans?plan=Plan2026&program=CS")).EnumerateArray().Where(p => p.GetProperty("yearLevel").GetInt32() == 1).ToList();
        Assert.Equal(3, plans.Count);
        await AffectedAsync(await admin.DeleteAsync($"/api/settings/plans/{plans.Single(p => p.GetProperty("courseGroupId").GetInt32() == a).GetProperty("id").GetInt32()}"), fallVersion);
        foreach (var p in plans) Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/settings/plans/{p.GetProperty("id").GetInt32()}?confirm=true")).StatusCode);
        Assert.Equal([placeholder], await GroupAsync("2026-CS-Y1"));
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>("/api/settings/plans?plan=Plan2026&program=DSAI")).EnumerateArray());
    }

    private async Task<int[]> GroupAsync(string name)
    {
        var list = await admin.GetFromJsonAsync<JsonElement>("/api/clash-groups");
        var found = list.EnumerateArray().Where(g => g.GetProperty("name").GetString() == name).ToList();
        return found.Count == 0 ? [] : found.Single().GetProperty("courseGroupIds").EnumerateArray().Select(x => x.GetInt32()).ToArray();
    }

    [DbFact]
    public async Task Impossible_plan_rows_are_refused()
    {
        await StartAsync();
        const string url = "/api/settings/plans";
        await JsonAsync(await admin.PostAsJsonAsync(url, Plan(unused, semester: "Y2-S1")), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PostAsJsonAsync(url, Plan(unused, semester: "Autumn")), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PostAsJsonAsync(url, Plan(unused, year: 5)), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PostAsJsonAsync(url, Plan(999999)), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PostAsJsonAsync(url, new { plan = 2030, program = "CS", yearLevel = 1, semester = "Y1-S1", isElective = false, courseGroupId = unused }), HttpStatusCode.BadRequest);
        await RuleAsync(await admin.PostAsJsonAsync(url, Plan(placeholder)), "HC-029");
        await RefusedAsync(await admin.PostAsJsonAsync(url, Plan(a, semester: "Y1-S1")), "already in Y1-S1");
        await JsonAsync(await admin.PostAsJsonAsync(url, Plan(unused, semester: "Summer")), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"{url}/999999", Plan(unused))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"{url}/999999")).StatusCode);
    }

    // ---------- Manual clash groups (FR-016, HC-024) ----------

    [DbFact]
    public async Task A_manual_group_counts_in_the_evaluation_and_generated_groups_are_not_edited()
    {
        await StartAsync();
        await using (var db = database.CreateContext())   // Block and A at the same time: no group holds both yet
            await db.Assignments.Where(x => x.VersionId == fallVersion && x.SectionId == sectionA).ExecuteUpdateAsync(u => u.SetProperty(x => x.StartSlot, 5));
        Assert.DoesNotContain((await EvaluateAsync(fallVersion)).HardViolations, v => v.RuleId == "HC-024");

        await AffectedAsync(await admin.PostAsJsonAsync("/api/clash-groups", Group("Extra", [a, block])), fallVersion);
        var id = (await JsonAsync(await admin.PostAsJsonAsync("/api/clash-groups", Group("Extra", [a, block], confirm: true)), HttpStatusCode.Created)).GetProperty("id").GetInt32();
        Assert.StartsWith("Extra:", Assert.Single((await EvaluateAsync(fallVersion)).HardViolations, v => v.RuleId == "HC-024").Message);
        // Students see the groups of the study plans only (D-62).
        var published = await admin.GetFromJsonAsync<JsonElement>($"/api/terms/{fallId}/published-groups");
        Assert.Equal("2026-CS-Y1", Assert.Single(published.EnumerateArray()).GetProperty("name").GetString());

        await JsonAsync(await admin.PutAsJsonAsync($"/api/clash-groups/{id}", Group("Renamed", [block, a])), HttpStatusCode.OK);   // a name changes no score
        await AffectedAsync(await admin.PutAsJsonAsync($"/api/clash-groups/{id}", Group("Renamed", [unused, b], year: 4)), fallVersion);
        await JsonAsync(await admin.PutAsJsonAsync($"/api/clash-groups/{id}", Group("Renamed", [b, a], confirm: true)), HttpStatusCode.OK);
        Assert.Equal([a, b], await GroupAsync("Renamed"));
        await AffectedAsync(await admin.DeleteAsync($"/api/clash-groups/{id}"), fallVersion);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/clash-groups/{id}?confirm=true")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/clash-groups/{id}")).StatusCode);

        var generated = (await admin.GetFromJsonAsync<JsonElement>("/api/clash-groups"))[0];
        Assert.False(generated.GetProperty("isManual").GetBoolean());
        var url = $"/api/clash-groups/{generated.GetProperty("id").GetInt32()}";
        await RefusedAsync(await admin.PutAsJsonAsync(url, Group("Mine", [a, b], confirm: true)), "generated from the study plans");
        await RefusedAsync(await admin.DeleteAsync($"{url}?confirm=true"), "generated from the study plans");
    }

    [DbFact]
    public async Task Impossible_clash_groups_are_refused()
    {
        await StartAsync();
        const string url = "/api/clash-groups";
        await JsonAsync(await admin.PostAsJsonAsync(url, Group("2022-CS-Y4", [a, b])), HttpStatusCode.BadRequest);   // the name of a generated group
        await JsonAsync(await admin.PostAsJsonAsync(url, Group("X", [a, a])), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PostAsJsonAsync(url, Group("X", [a, 999999])), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PostAsJsonAsync(url, Group(" ", [a, b])), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PostAsJsonAsync(url, Group("X", [a, b], year: 0)), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PostAsJsonAsync(url, Group("Same", [a, b], year: 4)), HttpStatusCode.Created);
        await RefusedAsync(await admin.PostAsJsonAsync(url, Group("SAME", [a, b], year: 4)), "already exists");
    }

    // ---------- Program names (FR-010) ----------

    [DbFact]
    public async Task Programs_can_be_renamed_but_not_added()
    {
        await StartAsync();
        var names = (await admin.GetFromJsonAsync<JsonElement>("/api/settings/programs")).EnumerateArray().ToDictionary(p => p.GetProperty("program").GetString()!, p => p.GetProperty("name").GetString());
        Assert.Equal(new Dictionary<string, string?> { ["CS"] = "Computer Science", ["CYS"] = "Cybersecurity", ["DSAI"] = "Data Science and Artificial Intelligence" }, names);
        var saved = await JsonAsync(await admin.PutAsJsonAsync("/api/settings/programs/CYS", new { name = " Cyber Security " }), HttpStatusCode.OK);
        Assert.Equal("Cyber Security", saved.GetProperty("name").GetString());
        await RefusedAsync(await admin.PutAsJsonAsync("/api/settings/programs/CS", new { name = "cyber security" }), "already called");
        await JsonAsync(await admin.PutAsJsonAsync("/api/settings/programs/CS", new { name = " " }), HttpStatusCode.BadRequest);
        await JsonAsync(await admin.PutAsJsonAsync("/api/settings/programs/SE", new { name = "New" }), HttpStatusCode.BadRequest);   // adding one is future work
    }
}
