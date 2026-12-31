using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Solving;

namespace Timetabling.Api.Tests.Management;

/// <summary>
/// D-83, contract part D: adding halls (FR-014) and courses (FR-011, FR-052), and deactivating sections (FR-050, D-52), on a small
/// term of sample data: course "Sample" with sections 1 to 3 and course "Other" with section 1, all in one version. Sample 3 has no
/// instructor and is locked. Each test starts from an empty database.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class MasterDataTests(TestDatabase database) : IAsyncLifetime
{
    private TestApiFactory? factory;
    private HttpClient admin = null!;
    private int termId, courseId, otherId, instructorId, hallId;
    private int[] sample = [];
    private int other;
    private Guid versionId;

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(TestDatabase.ConnectionString)) return;
        await database.ResetAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        factory = new TestApiFactory();
        admin = factory.CreateClient();

        await using var db = database.CreateContext();
        var term = new Term { Name = "Fall 2026/27", Kind = TermKind.Fall, AcademicYearStart = 2026 };
        var course = new CourseGroup { Label = "Sample", Title = "Sample course", SectionLimit = 24, Codes = [new() { Code = "S100" }] };
        var second = new CourseGroup { Label = "Other", Title = "Sample course 2", SectionLimit = 24, Codes = [new() { Code = "S200" }] };
        var instructor = new Instructor { Name = "Sample instructor", Rank = Rank.AssistantProfessor };   // Sample data
        db.AddRange(term, course, second, instructor);
        // Year 1 in 2026/27 is on the 2026 plan (D-12), so this clash group is active and HC-024 is checked.
        db.Add(new ClashGroup { Name = "Sample group", Plan = PlanVersion.Plan2026, Program = StudyProgram.CS, YearLevel = 1, Courses = [course, second] });
        await db.SaveChangesAsync();
        db.Add(new Eligibility { InstructorId = instructor.Id, CourseGroupId = course.Id, Source = EligibilitySource.Ticked, TermId = term.Id });
        db.Add(new InstructorPreference { InstructorId = instructor.Id, TermId = term.Id, PreferredSlots = [1, 2] });
        var offering = new Offering { TermId = term.Id, CourseGroupId = course.Id, Sections = [new() { Number = 1 }, new() { Number = 2 }, new() { Number = 3 }] };
        var offering2 = new Offering { TermId = term.Id, CourseGroupId = second.Id, Sections = [new() { Number = 1 }] };
        db.AddRange(offering, offering2);
        await db.SaveChangesAsync();
        (termId, courseId, otherId, instructorId) = (term.Id, course.Id, second.Id, instructor.Id);
        sample = offering.Sections.OrderBy(s => s.Number).Select(s => s.Id).ToArray();
        other = offering2.Sections[0].Id;
        hallId = await db.Halls.Where(h => !h.HasComputers && h.Capacity >= 24).OrderBy(h => h.Id).Select(h => h.Id).FirstAsync();
        versionId = await AddVersionAsync(VersionStatus.Draft);
    }

    public async Task DisposeAsync()
    {
        if (factory is null) return;
        await factory.DisposeAsync();
        await database.ResetAsync();
    }

    private async Task<Guid> AddVersionAsync(VersionStatus status, VersionOrigin origin = VersionOrigin.Manual)
    {
        await using var db = database.CreateContext();
        var version = new TimetableVersion
        {
            Id = Guid.NewGuid(), TermId = termId, Name = "Sample version", Status = status, Origin = origin, CreatedAt = DateTimeOffset.UtcNow,
            Assignments =
            [
                new() { SectionId = sample[0], DayPatternId = 1, StartSlot = 1, HallId = hallId, InstructorId = instructorId },
                new() { SectionId = sample[1], DayPatternId = 1, StartSlot = 4, HallId = hallId, InstructorId = instructorId },
                new() { SectionId = sample[2], DayPatternId = 1, StartSlot = 3, HallId = hallId, LockTime = true, LockHall = true },
                new() { SectionId = other, DayPatternId = 1, StartSlot = 5, HallId = hallId },
            ],
        };
        db.Add(version);
        await db.SaveChangesAsync();
        return version.Id;
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == expected, $"Expected {expected}, got {r.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task SetActiveAsync(int section, bool active) =>
        await ReadAsync(await admin.PostAsync($"/api/sections/{section}/{(active ? "reactivate" : "deactivate")}", null), HttpStatusCode.NoContent);

    private Task<HttpResponseMessage> ActAsync(string role, Guid id, string action)
    {
        var client = factory!.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, role);
        return client.PostAsJsonAsync($"/api/versions/{id}/{action}", new { });
    }

    private Task<string> TextAsync(string url) => admin.GetStringAsync(url);

    private async Task<int[]> SectionsOfAsync(Guid version)
    {
        await using var db = database.CreateContext();
        return await db.Assignments.Where(a => a.VersionId == version).Select(a => a.SectionId).Order().ToArrayAsync();
    }

    private async Task<JsonElement> RunAsync(object body)
    {
        var run = await ReadAsync(await admin.PostAsJsonAsync("/api/runs", body), HttpStatusCode.Accepted);
        var url = $"/api/runs/{run.GetProperty("id").GetGuid()}";
        for (var i = 0; i < 240 && run.GetProperty("status").GetString() is "Queued" or "Running"; i++)
        {
            await Task.Delay(250);
            run = await admin.GetFromJsonAsync<JsonElement>(url);
        }
        Assert.True(run.GetProperty("status").GetString() == "Completed", run.ToString());
        return run;
    }

    // ---- sections

    [DbFact]
    public async Task Deactivating_sections_changes_no_figure_of_a_version_that_has_them()
    {
        string[] urls = [$"/api/versions/{versionId}/evaluation", $"/api/versions/{versionId}/acceptance", $"/api/versions/{versionId}/assignments"];
        var before = await Task.WhenAll(urls.Select(TextAsync));
        Assert.Equal(2, JsonDocument.Parse(before[1]).RootElement.GetProperty("a5Unassigned").GetInt32());

        foreach (var s in new[] { sample[1], sample[2], other }) await SetActiveAsync(s, false);   // Other has no active section left
        await SetActiveAsync(other, false);                                                       // again: nothing changes
        Assert.Equal(before, await Task.WhenAll(urls.Select(TextAsync)));

        // A manual move of another section still works and counts the inactive ones, as before.
        var move = await ReadAsync(await admin.PostAsJsonAsync($"/api/versions/{versionId}/assignments/{sample[0]}/validate",
            new { dayPatternId = 1, startSlot = 1, hallId, instructorId, lockTime = false, lockHall = false, lockInstructor = false }));
        Assert.Equal(2, move.GetProperty("before").GetProperty("unassignedCount").GetInt32());
        Assert.Empty(move.GetProperty("newHardViolations").EnumerateArray());

        // The offering answers say which sections are inactive.
        var list = (await admin.GetFromJsonAsync<JsonElement>($"/api/offerings/{termId}")).EnumerateArray().Single(o => o.GetProperty("label").GetString() == "Sample");
        var detail = await admin.GetFromJsonAsync<JsonElement>($"/api/offerings/{termId}/{courseId}");
        foreach (var o in new[] { list, detail })
            Assert.Equal([true, false, false], o.GetProperty("sections").EnumerateArray().Select(s => s.GetProperty("isActive").GetBoolean()));
        // A course without active sections needs no instructor (FR-050, D-61).
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>($"/api/offerings/{termId}/without-instructors")).GetProperty("courses").EnumerateArray());

        await ReadAsync(await admin.PostAsync("/api/sections/999999/deactivate", null), HttpStatusCode.NotFound);
        await ReadAsync(await admin.PostAsync("/api/sections/999999/reactivate", null), HttpStatusCode.NotFound);
    }

    [DbFact]
    public async Task A_version_with_an_inactive_section_is_not_submitted_or_published()
    {
        var approved = await AddVersionAsync(VersionStatus.Approved);
        await SetActiveAsync(sample[2], false);
        foreach (var (id, action) in new[] { (versionId, "submit"), (approved, "publish") })
        {
            var problem = await ReadAsync(await ActAsync("Admin", id, action), HttpStatusCode.Conflict);
            Assert.Contains("Sample 3", problem.GetProperty("detail").GetString());
            Assert.Equal(sample[2], Assert.Single(problem.GetProperty("inactiveSections").EnumerateArray()).GetProperty("sectionId").GetInt32());
        }

        // A copy leaves it out, also from its unassigned list, and can be submitted. The source keeps it.
        var copy = (await ReadAsync(await admin.PostAsync($"/api/versions/{versionId}/copy", null), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(new[] { sample[0], sample[1], other }.Order(), await SectionsOfAsync(copy));
        Assert.Equal(4, (await SectionsOfAsync(versionId)).Length);
        var submitted = await ReadAsync(await ActAsync("Admin", copy, "submit"));
        Assert.Equal(other, Assert.Single(submitted.GetProperty("unassignedSections").EnumerateArray()).GetProperty("sectionId").GetInt32());

        await SetActiveAsync(sample[2], true);
        await ReadAsync(await ActAsync("Admin", versionId, "submit"));
        await ReadAsync(await ActAsync("Admin", approved, "publish"));
    }

    [DbTheory]
    [InlineData("Genetic", true)]
    [InlineData("CpSat", true)]
    [InlineData("CpSat", false)]
    public async Task A_run_leaves_inactive_sections_out(string engine, bool fromVersion)
    {
        // Without a base version the run is hinted by the imported draft and takes its locks (FR-034).
        if (!fromVersion) await AddVersionAsync(VersionStatus.Draft, VersionOrigin.Import);
        await SetActiveAsync(sample[2], false);   // locked in the version
        await SetActiveAsync(other, false);       // the only section of a course in a clash group (HC-024)
        var run = await RunAsync(fromVersion
            ? new { termId, engine, baseVersionId = versionId, timeLimitSeconds = 3, workers = 2, seed = 1 }
            : new { termId, engine, timeLimitSeconds = 3, workers = 2, seed = 1 });
        var result = run.GetProperty("resultVersionId").GetGuid();

        Assert.Equal(sample[..2], await SectionsOfAsync(result));
        var evaluation = await admin.GetFromJsonAsync<JsonElement>($"/api/versions/{result}/evaluation");
        Assert.True(evaluation.GetProperty("isFeasible").GetBoolean(), evaluation.ToString());
        Assert.Empty(evaluation.GetProperty("unassignedSectionIds").EnumerateArray());
        if (fromVersion) await ReadAsync(await admin.GetAsync($"/api/versions/{result}/changes"));
        await ReadAsync(await ActAsync("Admin", result, "submit"));

        // Active again: the new version lacks the section, as with a section added later (HC-008).
        await SetActiveAsync(other, true);
        var acceptance = await admin.GetFromJsonAsync<JsonElement>($"/api/versions/{result}/acceptance");
        Assert.Equal(1, acceptance.GetProperty("a1HardByRule").GetProperty("HC-008").GetInt32());
    }

    [DbFact]
    public async Task Inactive_sections_are_not_part_of_the_run_inputs_and_a_term_without_active_ones_has_no_run()
    {
        await using var db = database.CreateContext();
        var builder = new ProblemInstanceBuilder(db);
        async Task<string> FingerprintAsync() =>
            RunInputs.DataFingerprint(await builder.BuildAsync(termId, null, versionId), await builder.LoadStartAsync(versionId));
        var all = await FingerprintAsync();
        await SetActiveAsync(sample[2], false);
        var without = await FingerprintAsync();
        Assert.NotEqual(all, without);
        var instance = await builder.BuildAsync(termId, null, versionId);
        Assert.DoesNotContain(instance.Sections, s => s.Id == sample[2]);
        Assert.Empty(instance.Locks);
        await SetActiveAsync(sample[2], true);
        Assert.Equal(all, await FingerprintAsync());

        foreach (var s in sample.Append(other)) await SetActiveAsync(s, false);
        await ReadAsync(await admin.PostAsJsonAsync("/api/runs", new { termId, engine = "Genetic" }), HttpStatusCode.BadRequest);
    }

    [DbFact]
    public async Task New_terms_start_without_inactive_sections()
    {
        await AddVersionAsync(VersionStatus.Draft, VersionOrigin.Import);
        await SetActiveAsync(sample[1], false);
        await SetActiveAsync(other, false);

        // FR-050: pre-filled from last year.
        var next = (await ReadAsync(await admin.PostAsJsonAsync("/api/terms", new { kind = "Fall", academicYearStart = 2027 }), HttpStatusCode.Created)).GetProperty("id").GetInt32();
        var prefilled = await ReadAsync(await admin.PostAsync($"/api/terms/{next}/prefill-offering", null));
        var course = Assert.Single(prefilled.GetProperty("courses").EnumerateArray());
        Assert.Equal((courseId, 2), (course.GetProperty("courseGroupId").GetInt32(), course.GetProperty("sectionCount").GetInt32()));

        // D-79: a copied term, with the imported draft.
        await using var db = database.CreateContext();
        var copy = await new TermCopier(db).CopyAsync(await db.Terms.SingleAsync(t => t.Id == termId), "Sample copy");
        Assert.Equal((1, 2, 1, 2), (copy.Offerings, copy.Sections, copy.Versions, copy.Assignments));
        var numbers = await db.Offerings.Where(o => o.TermId == copy.Term.Id).SelectMany(o => o.Sections).Where(s => s.IsActive).Select(s => s.Number).Order().ToArrayAsync();
        Assert.Equal([1, 3], numbers);
    }

    [DbFact]
    public async Task The_number_of_sections_counts_inactive_ones_and_a_used_section_is_still_not_deleted()
    {
        await SetActiveAsync(sample[2], false);
        var url = $"/api/offerings/{termId}/{courseId}/section-count";
        await ReadAsync(await admin.PutAsJsonAsync(url, new { count = 2 }), HttpStatusCode.Conflict);
        var grown = await ReadAsync(await admin.PutAsJsonAsync(url, new { count = 4 }));
        Assert.Equal([(1, true), (2, true), (3, false), (4, true)],
            grown.GetProperty("sections").EnumerateArray().Select(s => (s.GetProperty("number").GetInt32(), s.GetProperty("isActive").GetBoolean())));
    }

    // ---- halls

    [DbFact]
    public async Task A_new_hall_is_unique_and_usable_at_once()
    {
        var response = await admin.PostAsJsonAsync("/api/halls", new { code = " T-900 ", capacity = 40, hasComputers = false, equipment = " ", building = " Sample building " });
        var hall = await ReadAsync(response, HttpStatusCode.Created);
        var id = hall.GetProperty("id").GetInt32();
        Assert.Equal(hall.GetRawText(), (await admin.GetFromJsonAsync<JsonElement>(response.Headers.Location)).GetRawText());
        Assert.Equal(("T-900", 40, true, "Sample building"), (hall.GetProperty("code").GetString(), hall.GetProperty("capacity").GetInt32(),
            hall.GetProperty("isActive").GetBoolean(), hall.GetProperty("building").GetString()));
        Assert.Equal(JsonValueKind.Null, hall.GetProperty("equipment").ValueKind);
        var listed = (await admin.GetFromJsonAsync<JsonElement>("/api/halls")).EnumerateArray().ToList();
        Assert.Equal("Sample building", listed.Single(h => h.GetProperty("id").GetInt32() == id).GetProperty("building").GetString());
        Assert.Equal(12, listed.Count(h => h.GetProperty("building").ValueKind == JsonValueKind.Null));   // the seeded halls (D-18)

        // Codes and aliases are one set of names, in any case (D-18).
        await ReadAsync(await admin.PostAsJsonAsync($"/api/halls/{id}/aliases", new { alias = "Sample hall" }));
        foreach (var code in new[] { "t-900", "S-207", "w-b07", "sample HALL" })
            await ReadAsync(await admin.PostAsJsonAsync("/api/halls", new { code, capacity = 30, hasComputers = false }), HttpStatusCode.Conflict);
        await ReadAsync(await admin.PostAsJsonAsync($"/api/halls/{hallId}/aliases", new { alias = "T-900" }), HttpStatusCode.Conflict);
        foreach (var bad in new object[] { new { code = " ", capacity = 30, hasComputers = false }, new { code = "T-901", capacity = 0, hasComputers = false }, new { code = "T-901", capacity = 30 } })
            await ReadAsync(await admin.PostAsJsonAsync("/api/halls", bad), HttpStatusCode.BadRequest);

        // Two requests at once: one hall.
        var twice = await Task.WhenAll(new[] { "T-902", "t-902" }.Select(code => admin.PostAsJsonAsync("/api/halls", new { code, capacity = 30, hasComputers = false })));
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], twice.Select(r => r.StatusCode).Order());

        // Manual move into it, and a section that fits in no other hall (HC-004).
        var move = new { dayPatternId = 1, startSlot = 1, hallId = id, instructorId, lockTime = false, lockHall = false, lockInstructor = false };
        Assert.Equal(id, (await ReadAsync(await admin.PutAsJsonAsync($"/api/versions/{versionId}/assignments/{sample[0]}", move))).GetProperty("assignment").GetProperty("hallId").GetInt32());
        await using (var db = database.CreateContext())
        {
            await db.CourseGroups.Where(g => g.Id == otherId).ExecuteUpdateAsync(s => s.SetProperty(g => g.SectionLimit, 38));
            await db.Assignments.ExecuteUpdateAsync(s => s.SetProperty(a => a.LockTime, false).SetProperty(a => a.LockHall, false));
        }
        var result = (await RunAsync(new { termId, engine = "CpSat", timeLimitSeconds = 3, workers = 2, seed = 1 })).GetProperty("resultVersionId").GetGuid();
        await using (var db = database.CreateContext())
            Assert.Equal(id, await db.Assignments.Where(a => a.VersionId == result && a.SectionId == other).Select(a => a.HallId).SingleAsync());

        // The building is part of the PUT; leaving it out clears it, as with the equipment.
        var put = await ReadAsync(await admin.PutAsJsonAsync($"/api/halls/{id}", new { capacity = 40, hasComputers = false, isActive = true, building = "B2" }));
        Assert.Equal("B2", put.GetProperty("building").GetString());
        put = await ReadAsync(await admin.PutAsJsonAsync($"/api/halls/{id}", new { capacity = 40, hasComputers = false, isActive = true }));
        Assert.Equal(JsonValueKind.Null, put.GetProperty("building").ValueKind);
    }

    // ---- courses

    private static Dictionary<string, object?> Course(string label, params string[] codes) => new()
    {
        ["label"] = label, ["title"] = "Sample course 3", ["pearson"] = "None", ["needsComputers"] = false, ["isOnline"] = false,
        ["meetingSlots"] = 1, ["isTimetabled"] = true, ["codes"] = codes,
    };

    private Task<HttpResponseMessage> PostCourseAsync(Dictionary<string, object?> body, string? field = null, object? value = null)
    {
        if (field is not null) body[field] = value;
        return admin.PostAsJsonAsync("/api/course-groups", body);
    }

    [DbFact]
    public async Task A_new_course_gets_its_limit_and_is_in_no_clash_group()
    {
        var response = await PostCourseAsync(Course(" New Course ", " N1 ", "n1", "N2"), "pearson", "HND");
        var course = await ReadAsync(response, HttpStatusCode.Created);
        var id = course.GetProperty("id").GetInt32();
        Assert.Equal(course.GetRawText(), (await admin.GetFromJsonAsync<JsonElement>(response.Headers.Location)).GetRawText());
        Assert.Equal(("New Course", 22, 0), (course.GetProperty("label").GetString(), course.GetProperty("sectionLimit").GetInt32(), course.GetProperty("clashGroupCount").GetInt32()));
        Assert.Equal(["N1", "N2"], course.GetProperty("codes").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(1, (await admin.GetFromJsonAsync<JsonElement>($"/api/course-groups/{courseId}")).GetProperty("clashGroupCount").GetInt32());
        var plain = await ReadAsync(await PostCourseAsync(Course("Project work", "N3"), "isTimetabled", false), HttpStatusCode.Created);
        Assert.Equal((24, false), (plain.GetProperty("sectionLimit").GetInt32(), plain.GetProperty("isTimetabled").GetBoolean()));   // D-20, D-08

        // 409: label in any case, a workbook spelling of another course (D-37), a code in any case.
        foreach (var body in new[] { Course("new course", "N9"), Course("Foc", "N9"), Course("Ninth", "s100") })
            await ReadAsync(await PostCourseAsync(body), HttpStatusCode.Conflict);
        // 400: the workbook import would read these labels as a section number or day; missing or wrong fields.
        foreach (var label in new[] { "Capstone 2", "Capstone2", "Capstone MO", " " })
            await ReadAsync(await PostCourseAsync(Course(label, "N9")), HttpStatusCode.BadRequest);
        await ReadAsync(await PostCourseAsync(Course("Ninth")), HttpStatusCode.BadRequest);
        await ReadAsync(await PostCourseAsync(Course("Ninth", " ")), HttpStatusCode.BadRequest);
        await ReadAsync(await PostCourseAsync(Course("Ninth", "N9"), "pearson", 7), HttpStatusCode.BadRequest);
        await ReadAsync(await PostCourseAsync(Course("Ninth", "N9"), "isTimetabled", null), HttpStatusCode.BadRequest);
        var rule = await ReadAsync(await PostCourseAsync(Course("Ninth", "N9"), "meetingSlots", 3), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("HC-013", rule.GetProperty("ruleId").GetString());

        // Offered with a section, it is in the next run.
        await ReadAsync(await admin.PostAsJsonAsync($"/api/offerings/{termId}", new { courseGroupId = id, sectionCount = 1 }), HttpStatusCode.Created);
        await using var db = database.CreateContext();
        var instance = await new ProblemInstanceBuilder(db).BuildAsync(termId);
        Assert.Contains(instance.Sections, s => s.CourseId == id && s.Size == 22);
        Assert.DoesNotContain(instance.ClashGroups, g => g.CourseIds.Contains(id));
    }
}
