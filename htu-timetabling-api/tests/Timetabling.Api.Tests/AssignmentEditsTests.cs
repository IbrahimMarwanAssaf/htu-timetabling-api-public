using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Tests.Import;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver.Model;

namespace Timetabling.Api.Tests;

/// <summary>
/// Manual moves with re-validation (FR-036, FR-032, NFR-014), "what if" validation, locks (FR-035, HC-014) and
/// re-optimisation from a version (FR-034) through the API, on the imported Fall 2026/27 data. Each test edits its own
/// "copy as Manual draft" of the imported version (D-50), so the manual draft other tests read stays unchanged.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class AssignmentEditsTests(TestDatabase database)
{
    private sealed record Setup(WebApplicationFactory<Program> Factory, HttpClient Client, int TermId, Guid ImportId, Guid VersionId,
        ProblemInstance Instance, Dictionary<int, Assignment> Assignments);

    private async Task<Setup> StartAsync()
    {
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!;
        await new SourceDataImporter(database.CreateContext).ImportAsync(dir);
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);

        await using var db = database.CreateContext();
        var term = await db.Terms.SingleAsync(t => t.Name == "Fall 2026/27");
        var importId = await db.TimetableVersions.Where(v => v.TermId == term.Id && v.Origin == VersionOrigin.Import)
            .OrderBy(v => v.CreatedAt).Select(v => v.Id).FirstAsync();
        var instance = await new ProblemInstanceBuilder(db).BuildAsync(term.Id);

        // D-50: the imported draft is not edited; tests edit a "copy as Manual draft".
        var factory = new TestApiFactory();
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync($"/api/versions/{importId}/copy", new { name = "Test copy (manual edits)" });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var copy = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Manual", copy.GetProperty("origin").GetString());
        Assert.Equal("Draft", copy.GetProperty("status").GetString());
        Assert.Equal(importId, copy.GetProperty("copiedFromVersionId").GetGuid());
        var copyId = copy.GetProperty("id").GetGuid();
        var assignments = await db.Assignments.AsNoTracking().Where(a => a.VersionId == copyId).ToDictionaryAsync(a => a.SectionId);
        Assert.Equal(await db.Assignments.CountAsync(a => a.VersionId == importId), assignments.Count);
        return new Setup(factory, client, term.Id, importId, copyId, instance, assignments);
    }

    private static object Body(int pattern, int start, int? hall, int? instructor, bool lockTime = false, bool lockHall = false, bool lockInstructor = false) =>
        new { dayPatternId = pattern, startSlot = start, hallId = hall, instructorId = instructor, lockTime, lockHall, lockInstructor };

    private static object Same(Assignment a) => Body(a.DayPatternId, a.StartSlot, a.HallId, a.InstructorId);

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> AssignmentAsync(HttpClient client, Guid versionId, int sectionId) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/versions/{versionId}/assignments"))
        .EnumerateArray().Single(a => a.GetProperty("sectionId").GetInt32() == sectionId);

    private static IEnumerable<JsonElement> Rules(JsonElement result, string list, string ruleId) =>
        result.GetProperty(list).EnumerateArray().Where(v => v.GetProperty("ruleId").GetString() == ruleId);

    /// <summary>Section A can move into section B's time and hall (both inside A's domain): a hall clash (HC-002).</summary>
    private static (Assignment A, Assignment B) ClashPair(Setup s)
    {
        var domains = Domains.Build(s.Instance).ToDictionary(d => d.Section.Id);
        return (from a in s.Assignments.Values
                from b in s.Assignments.Values
                where a.SectionId != b.SectionId && b.HallId is not null && domains.ContainsKey(a.SectionId)
                      && (a.DayPatternId, a.StartSlot) != (b.DayPatternId, b.StartSlot)
                      && domains[a.SectionId].Halls.Contains(b.HallId)
                      && domains[a.SectionId].Times.Contains((b.DayPatternId, b.StartSlot))
                      && domains[a.SectionId].Course.MeetingSlots == 1
                select (a, b)).First();
    }

    [DbFact]
    public async Task Validate_scores_without_saving_and_move_saves_with_the_evaluators_verdict()
    {
        var s = await StartAsync();
        using var app = s.Factory;
        var (a, b) = ClashPair(s);
        var url = $"/api/versions/{s.VersionId}/assignments/{a.SectionId}";
        var move = Body(b.DayPatternId, b.StartSlot, b.HallId, a.InstructorId);

        // What if (FR-036): the verdict, nothing saved.
        var preview = await OkAsync(await s.Client.PostAsJsonAsync($"{url}/validate", move));
        Assert.False(preview.GetProperty("saved").GetBoolean());
        var clash = Assert.Single(Rules(preview, "newHardViolations", "HC-002"),
            v => v.GetProperty("sectionIds").EnumerateArray().Select(x => x.GetInt32()).Order().SequenceEqual(new[] { a.SectionId, b.SectionId }.Order()));
        Assert.Equal(b.HallId, clash.GetProperty("hallId").GetInt32());
        var after = preview.GetProperty("after");
        Assert.Equal(after.GetProperty("softPenalty").GetInt64() - preview.GetProperty("before").GetProperty("softPenalty").GetInt64(),
            preview.GetProperty("softPenaltyChange").GetInt64());
        Assert.Equal(b.StartSlot, preview.GetProperty("assignment").GetProperty("startSlot").GetInt32());
        Assert.Equal(a.StartSlot, (await AssignmentAsync(s.Client, s.VersionId, a.SectionId)).GetProperty("startSlot").GetInt32());

        // Move: saved, and the version's evaluation is the verdict returned (NFR-006).
        var moved = await OkAsync(await s.Client.PutAsJsonAsync(url, move));
        Assert.True(moved.GetProperty("saved").GetBoolean());
        var saved = await AssignmentAsync(s.Client, s.VersionId, a.SectionId);
        Assert.Equal((b.DayPatternId, b.StartSlot, b.HallId), (saved.GetProperty("dayPatternId").GetInt32(), saved.GetProperty("startSlot").GetInt32(),
            (int?)saved.GetProperty("hallId").GetInt32()));
        var evaluation = await s.Client.GetFromJsonAsync<JsonElement>($"/api/versions/{s.VersionId}/evaluation");
        Assert.Equal(moved.GetProperty("after").GetProperty("hardViolationCount").GetInt32(), evaluation.GetProperty("hardViolationCount").GetInt32());
        Assert.Equal(moved.GetProperty("after").GetProperty("softPenalty").GetInt64(), evaluation.GetProperty("softPenalty").GetInt64());

        // Moving back resolves the clash.
        var back = await OkAsync(await s.Client.PutAsJsonAsync(url, Same(a)));
        Assert.Contains(Rules(back, "resolvedHardViolations", "HC-002"), v => v.GetProperty("hallId").GetInt32() == b.HallId);
    }

    [DbFact]
    public async Task Values_outside_the_domain_return_422_with_the_rule_id()
    {
        var s = await StartAsync();
        using var app = s.Factory;
        var courses = s.Instance.Courses.ToDictionary(c => c.Id);
        async Task<JsonElement> Unprocessable(int sectionId, object body)
        {
            var r = await s.Client.PutAsJsonAsync($"/api/versions/{s.VersionId}/assignments/{sectionId}", body);
            Assert.True(r.StatusCode == HttpStatusCode.UnprocessableEntity, $"{r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
            Assert.Equal("application/problem+json", r.Content.Headers.ContentType?.MediaType);
            return await r.Content.ReadFromJsonAsync<JsonElement>();
        }
        static string[] Ids(JsonElement p) => p.GetProperty("violations").EnumerateArray().Select(v => v.GetProperty("ruleId").GetString()!).ToArray();

        // HC-023: a course that needs computers in a hall without computers.
        var pc = s.Instance.Sections.First(x => courses[x.CourseId] is { NeedsComputers: true, IsOnline: false, FixedHallIds.Count: 0 } && s.Assignments.ContainsKey(x.Id));
        var plain = s.Instance.Halls.First(h => !h.HasComputers);
        var a = s.Assignments[pc.Id];
        var problem = await Unprocessable(pc.Id, Body(a.DayPatternId, a.StartSlot, plain.Id, a.InstructorId));
        Assert.Contains("HC-023", Ids(problem));
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("ruleId").GetString()));

        // HC-009: an instructor who is not eligible for the course (D-23).
        var stranger = s.Instance.Instructors.First(i => !i.EligibleCourseIds.Contains(pc.CourseId));
        Assert.Equal(["HC-009"], Ids(await Unprocessable(pc.Id, Body(a.DayPatternId, a.StartSlot, a.HallId, stranger.Id))));

        // HC-012: a day pattern not allowed in a Fall term (D-04), HC-013: a block that runs past the last slot.
        if (s.Instance.Patterns.FirstOrDefault(p => !p.Allowed) is { } summerOnly)
            Assert.Contains("HC-012", Ids(await Unprocessable(pc.Id, Body(summerOnly.Id, a.StartSlot, a.HallId, a.InstructorId))));
        Assert.Contains("HC-013", Ids(await Unprocessable(pc.Id, Body(a.DayPatternId, s.Instance.SlotCount + 1, a.HallId, a.InstructorId))));

        // HC-028: a non-online section needs a hall.
        Assert.Contains("HC-028", Ids(await Unprocessable(pc.Id, Body(a.DayPatternId, a.StartSlot, null, a.InstructorId))));

        // Nothing was saved by the refused requests.
        Assert.Equal(a.HallId, (await AssignmentAsync(s.Client, s.VersionId, pc.Id)).GetProperty("hallId").GetInt32());

        // Request errors: unknown hall (400), unknown version or section (404), missing fields (400).
        Assert.Equal(HttpStatusCode.BadRequest,
            (await s.Client.PutAsJsonAsync($"/api/versions/{s.VersionId}/assignments/{pc.Id}", Body(a.DayPatternId, a.StartSlot, 99999, null))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await s.Client.PutAsJsonAsync($"/api/versions/{Guid.NewGuid()}/assignments/{pc.Id}", Same(a))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await s.Client.PutAsJsonAsync($"/api/versions/{s.VersionId}/assignments/999999", Same(a))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await s.Client.PutAsJsonAsync($"/api/versions/{s.VersionId}/assignments/{pc.Id}", new { dayPatternId = a.DayPatternId })).StatusCode);
    }

    [DbFact]
    public async Task Locks_are_saved_and_a_run_from_the_base_version_keeps_them()
    {
        var s = await StartAsync();
        using var app = s.Factory;
        var (a, b) = ClashPair(s);

        // Lock all three parts of A without moving it (FR-035); lock B's time through a move request with its own values.
        var locked = await OkAsync(await s.Client.PutAsJsonAsync($"/api/versions/{s.VersionId}/assignments/{a.SectionId}/locks",
            new { lockTime = true, lockHall = true, lockInstructor = true }));
        Assert.True(locked.GetProperty("lockTime").GetBoolean() && locked.GetProperty("lockHall").GetBoolean() && locked.GetProperty("lockInstructor").GetBoolean());
        var moved = await OkAsync(await s.Client.PutAsJsonAsync($"/api/versions/{s.VersionId}/assignments/{b.SectionId}",
            Body(b.DayPatternId, b.StartSlot, b.HallId, b.InstructorId, lockTime: true)));
        Assert.True(moved.GetProperty("assignment").GetProperty("lockTime").GetBoolean());
        Assert.False(moved.GetProperty("assignment").GetProperty("lockHall").GetBoolean());

        // Re-optimisation from this version (FR-034): the GA keeps the locked values (HC-014) and the flags carry over.
        var start = await s.Client.PostAsJsonAsync("/api/runs",
            new { termId = s.TermId, engine = "Genetic", baseVersionId = s.VersionId, timeLimitSeconds = 8, workers = 4, seed = 1 });
        Assert.True(start.StatusCode == HttpStatusCode.Accepted, await start.Content.ReadAsStringAsync());
        var run = await start.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(s.VersionId, run.GetProperty("baseVersionId").GetGuid());
        var id = run.GetProperty("id").GetGuid();
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (run.GetProperty("status").GetString() is "Queued" or "Running" && DateTime.UtcNow < deadline)
        {
            await Task.Delay(500);
            run = await s.Client.GetFromJsonAsync<JsonElement>($"/api/runs/{id}");
        }
        Assert.True(run.GetProperty("status").GetString() == "Completed", run.ToString());
        var result = run.GetProperty("resultVersionId").GetGuid();

        var ra = await AssignmentAsync(s.Client, result, a.SectionId);
        Assert.Equal((a.DayPatternId, a.StartSlot, a.HallId, a.InstructorId),
            (ra.GetProperty("dayPatternId").GetInt32(), ra.GetProperty("startSlot").GetInt32(),
             ra.GetProperty("hallId").ValueKind == JsonValueKind.Null ? null : (int?)ra.GetProperty("hallId").GetInt32(),
             ra.GetProperty("instructorId").ValueKind == JsonValueKind.Null ? null : (int?)ra.GetProperty("instructorId").GetInt32()));
        Assert.True(ra.GetProperty("lockTime").GetBoolean() && ra.GetProperty("lockHall").GetBoolean() && ra.GetProperty("lockInstructor").GetBoolean());
        var rb = await AssignmentAsync(s.Client, result, b.SectionId);
        Assert.Equal((b.DayPatternId, b.StartSlot), (rb.GetProperty("dayPatternId").GetInt32(), rb.GetProperty("startSlot").GetInt32()));
        Assert.True(rb.GetProperty("lockTime").GetBoolean());
        Assert.False(rb.GetProperty("lockHall").GetBoolean());

        // A base version that does not exist is a validation error.
        var bad = await s.Client.PostAsJsonAsync("/api/runs", new { termId = s.TermId, engine = "Genetic", baseVersionId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.True((await bad.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("BaseVersionId", out _));
    }

    [DbFact]
    public async Task Only_Draft_versions_other_than_the_import_can_be_edited_and_copies_keep_locks()
    {
        var s = await StartAsync();
        using var app = s.Factory;
        var a = s.Assignments.Values.First();
        async Task AssertConflict(HttpResponseMessage r)
        {
            Assert.True(r.StatusCode == HttpStatusCode.Conflict, $"{r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
            var detail = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString();
            Assert.Contains("D-50", detail);
            Assert.Contains("Use 'Copy as Manual draft' and edit the copy.", detail);
            Assert.DoesNotContain("/api/", detail);   // shown to the user
        }

        // D-50: the imported manual draft is never edited, not even its locks.
        await AssertConflict(await s.Client.PutAsJsonAsync($"/api/versions/{s.ImportId}/assignments/{a.SectionId}", Same(a)));
        await AssertConflict(await s.Client.PostAsJsonAsync($"/api/versions/{s.ImportId}/assignments/{a.SectionId}/validate", Same(a)));
        await AssertConflict(await s.Client.PutAsJsonAsync($"/api/versions/{s.ImportId}/assignments/{a.SectionId}/locks",
            new { lockTime = true, lockHall = false, lockInstructor = false }));

        // Lock in the Draft copy, then copy the copy: locks travel, the source is recorded (no body = default name).
        await OkAsync(await s.Client.PutAsJsonAsync($"/api/versions/{s.VersionId}/assignments/{a.SectionId}/locks",
            new { lockTime = true, lockHall = false, lockInstructor = true }));
        var r = await s.Client.PostAsync($"/api/versions/{s.VersionId}/copy", null);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var second = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Copy of Test copy (manual edits)", second.GetProperty("name").GetString());
        Assert.Equal(s.VersionId, second.GetProperty("copiedFromVersionId").GetGuid());
        var secondId = second.GetProperty("id").GetGuid();
        var copied = await AssignmentAsync(s.Client, secondId, a.SectionId);
        Assert.True(copied.GetProperty("lockTime").GetBoolean() && copied.GetProperty("lockInstructor").GetBoolean());
        Assert.False(copied.GetProperty("lockHall").GetBoolean());
        Assert.Equal(s.VersionId, (await s.Client.GetFromJsonAsync<JsonElement>($"/api/versions/{secondId}")).GetProperty("copiedFromVersionId").GetGuid());

        // A version that is no longer Draft (set directly here; VersionWorkflowTests covers the workflow) returns 409.
        await using (var db = database.CreateContext())
            await db.TimetableVersions.Where(v => v.Id == secondId).ExecuteUpdateAsync(x => x.SetProperty(v => v.Status, VersionStatus.UnderReview));
        await AssertConflict(await s.Client.PutAsJsonAsync($"/api/versions/{secondId}/assignments/{a.SectionId}", Same(a)));
        Assert.Equal(HttpStatusCode.NotFound, (await s.Client.PostAsync($"/api/versions/{Guid.NewGuid()}/copy", null)).StatusCode);
    }
}
