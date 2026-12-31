using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Timetabling.Domain;
using Timetabling.Domain.Entities;

namespace Timetabling.Api.Tests;

/// <summary>
/// Approval workflow, status history and visibility per role (D-30, D-51, D-54, D-57, FR-044, FR-059, FR-049, NFR-010) on a small
/// term of sample data: one course with three sections, where section 3 has no instructor. Each test starts from an
/// empty database and the class empties it again at the end.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class VersionWorkflowTests(TestDatabase database) : IAsyncLifetime
{
    private const string InstructorName = "Sample instructor";   // Sample data
    private TestApiFactory? factory;
    private int termId;
    private int instructorId;
    private int hallId;
    private int[] sectionIds = [];

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(TestDatabase.ConnectionString)) return;
        await database.ResetAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        factory = new TestApiFactory();

        await using var db = database.CreateContext();
        var term = new Term { Name = "Sample term", Kind = TermKind.Fall, AcademicYearStart = 2026 };
        var course = new CourseGroup { Label = "Sample", Title = "Sample course", SectionLimit = 24 };
        var instructor = new Instructor { Name = InstructorName, Rank = Rank.AssistantProfessor };
        db.AddRange(term, course, instructor);
        await db.SaveChangesAsync();
        db.Add(new Eligibility { InstructorId = instructor.Id, CourseGroupId = course.Id, Source = EligibilitySource.Ticked, TermId = term.Id });
        db.Add(new InstructorPreference { InstructorId = instructor.Id, TermId = term.Id, PreferredSlots = [1, 2] });
        var offering = new Offering { TermId = term.Id, CourseGroupId = course.Id, Sections = [new() { Number = 1 }, new() { Number = 2 }, new() { Number = 3 }] };
        db.Add(offering);
        await db.SaveChangesAsync();
        (termId, instructorId) = (term.Id, instructor.Id);
        sectionIds = offering.Sections.OrderBy(s => s.Number).Select(s => s.Id).ToArray();
        hallId = await db.Halls.Where(h => !h.HasComputers && h.Capacity >= 24).OrderBy(h => h.Id).Select(h => h.Id).FirstAsync();
    }

    public async Task DisposeAsync()
    {
        if (factory is null) return;
        await factory.DisposeAsync();
        await database.ResetAsync();
    }

    /// <summary>A version without hard violations; with <paramref name="clash"/>, sections 1 and 2 share hall, time and instructor.</summary>
    private async Task<Guid> AddVersionAsync(VersionStatus status = VersionStatus.Draft, bool clash = false, string name = "Sample version",
        VersionOrigin origin = VersionOrigin.Manual)
    {
        await using var db = database.CreateContext();
        var version = new TimetableVersion
        {
            Id = Guid.NewGuid(), TermId = termId, Name = name, Status = status, Origin = origin, CreatedAt = DateTimeOffset.UtcNow,
            Assignments =
            [
                new() { SectionId = sectionIds[0], DayPatternId = 1, StartSlot = 1, HallId = hallId, InstructorId = instructorId },
                new() { SectionId = sectionIds[1], DayPatternId = 1, StartSlot = clash ? 1 : 2, HallId = hallId, InstructorId = instructorId },
                new() { SectionId = sectionIds[2], DayPatternId = 1, StartSlot = 3, HallId = hallId },
            ],
        };
        db.Add(version);
        await db.SaveChangesAsync();
        return version.Id;
    }

    private HttpClient As(string role)
    {
        var client = factory!.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, role);
        return client;
    }

    private Task<HttpResponseMessage> ActAsync(string role, Guid id, string action, string? comment = null) =>
        As(role).PostAsJsonAsync($"/api/versions/{id}/{action}", new { comment });

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage r, HttpStatusCode expected)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == expected, $"Expected {expected}, got {r.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private async Task<VersionStatus> StatusAsync(Guid id)
    {
        await using var db = database.CreateContext();
        return await db.TimetableVersions.Where(v => v.Id == id).Select(v => v.Status).SingleAsync();
    }

    [DbFact]
    public async Task Whole_workflow_with_return_resubmit_approve_publish_and_its_history()
    {
        var id = await AddVersionAsync();

        // Submit lists the unassigned sections (D-51, FR-058).
        var submitted = await ReadAsync(await ActAsync("Admin", id, "submit"), HttpStatusCode.OK);
        Assert.Equal("Draft", submitted.GetProperty("change").GetProperty("from").GetString());
        Assert.Equal("UnderReview", submitted.GetProperty("change").GetProperty("to").GetString());
        var unassigned = Assert.Single(submitted.GetProperty("unassignedSections").EnumerateArray());
        Assert.Equal((sectionIds[2], "Sample", 3), (unassigned.GetProperty("sectionId").GetInt32(), unassigned.GetProperty("label").GetString(),
            unassigned.GetProperty("sectionNumber").GetInt32()));

        // The Dean must say why a version comes back.
        var noComment = await ReadAsync(await ActAsync("Dean", id, "return", "  "), HttpStatusCode.BadRequest);
        Assert.True(noComment.GetProperty("errors").TryGetProperty("Comment", out _));
        Assert.Equal(VersionStatus.UnderReview, await StatusAsync(id));

        var returned = await ReadAsync(await ActAsync("Dean", id, "return", " Please assign section 3. "), HttpStatusCode.OK);
        Assert.Equal("Please assign section 3.", returned.GetProperty("change").GetProperty("comment").GetString());
        Assert.Equal(JsonValueKind.Null, returned.GetProperty("unassignedSections").ValueKind);

        // Returned = Draft again: it can be edited (D-50) and submitted again. A request without a body works too.
        var edit = await As("Admin").PutAsJsonAsync($"/api/versions/{id}/assignments/{sectionIds[2]}", Move(3, instructorId));
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        var again = await ReadAsync(await As("Admin").PostAsync($"/api/versions/{id}/submit", null), HttpStatusCode.OK);
        Assert.Empty(again.GetProperty("unassignedSections").EnumerateArray());

        await ReadAsync(await ActAsync("Dean", id, "approve", "Good."), HttpStatusCode.OK);
        var published = await ReadAsync(await ActAsync("Admin", id, "publish"), HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, published.GetProperty("supersededVersionId").ValueKind);
        Assert.Equal(VersionStatus.Published, await StatusAsync(id));

        foreach (var role in new[] { "Admin", "Dean" })
        {
            var history = await As(role).GetFromJsonAsync<JsonElement>($"/api/versions/{id}/history");
            Assert.Equal(
                ["Draft>UnderReview:", "UnderReview>Draft:Please assign section 3.", "Draft>UnderReview:", "UnderReview>Approved:Good.", "Approved>Published:"],
                history.EnumerateArray().Select(c => $"{c.GetProperty("from").GetString()}>{c.GetProperty("to").GetString()}:{c.GetProperty("comment").GetString()}"));
            Assert.All(history.EnumerateArray(), c => Assert.Equal("test", c.GetProperty("changedBy").GetString()));
            Assert.All(history.EnumerateArray(), c => Assert.InRange(c.GetProperty("changedAt").GetDateTimeOffset(), DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(1)));
        }
    }

    /// <summary>Every status × action × role: allowed only as D-51 says. The Dean does not see a Draft, so it is 404.</summary>
    [DbFact]
    public async Task Every_other_transition_is_refused()
    {
        var allowed = new Dictionary<(VersionStatus, string), (string Role, VersionStatus To)>
        {
            [(VersionStatus.Draft, "submit")] = ("Admin", VersionStatus.UnderReview),
            [(VersionStatus.UnderReview, "return")] = ("Dean", VersionStatus.Draft),
            [(VersionStatus.UnderReview, "approve")] = ("Dean", VersionStatus.Approved),
            [(VersionStatus.Approved, "publish")] = ("Admin", VersionStatus.Published),
        };
        foreach (var status in Enum.GetValues<VersionStatus>())
        foreach (var action in new[] { "submit", "return", "approve", "publish" })
        foreach (var role in new[] { "Admin", "Dean", "Instructor", "Student", "none" })
        {
            await using (var db = database.CreateContext()) await db.TimetableVersions.ExecuteDeleteAsync();
            var id = await AddVersionAsync(status);
            var actor = action is "submit" or "publish" ? "Admin" : "Dean";
            var ok = allowed.TryGetValue((status, action), out var a) && a.Role == role;
            var expected = ok ? HttpStatusCode.OK
                : role == "none" ? HttpStatusCode.Unauthorized
                : role != actor ? HttpStatusCode.Forbidden
                : role == "Dean" && status == VersionStatus.Draft ? HttpStatusCode.NotFound
                : HttpStatusCode.Conflict;

            var response = await ActAsync(role, id, action, "Sample comment");
            Assert.True(response.StatusCode == expected, $"{role} {action} on {status}: {response.StatusCode}, expected {expected}. {await response.Content.ReadAsStringAsync()}");
            if (expected == HttpStatusCode.Conflict)
                Assert.Contains("D-51", JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString());
            Assert.Equal(ok ? a.To : status, await StatusAsync(id));
            await using var check = database.CreateContext();
            Assert.Equal(ok ? 1 : 0, await check.VersionStatusChanges.CountAsync(c => c.VersionId == id));
        }
        Assert.Equal(HttpStatusCode.NotFound, (await ActAsync("Admin", Guid.NewGuid(), "submit")).StatusCode);
    }

    [DbFact]
    public async Task Hard_violations_block_submit_and_publish_with_the_rule_ids()
    {
        foreach (var (status, action) in new[] { (VersionStatus.Draft, "submit"), (VersionStatus.Approved, "publish") })   // D-51; BR-002
        {
            var id = await AddVersionAsync(status, clash: true);
            var problem = await ReadAsync(await ActAsync("Admin", id, action), HttpStatusCode.UnprocessableEntity);
            Assert.Equal(["HC-001", "HC-002"], problem.GetProperty("ruleIds").EnumerateArray().Select(r => r.GetString()));
            Assert.Contains("HC-001", problem.GetProperty("detail").GetString());
            Assert.Contains(problem.GetProperty("violations").EnumerateArray(), v => v.GetProperty("ruleId").GetString() == "HC-002"
                && v.GetProperty("sectionIds").EnumerateArray().Select(s => s.GetInt32()).Order().SequenceEqual(sectionIds[..2]));
            Assert.Equal(status, await StatusAsync(id));
        }
        await using var db = database.CreateContext();
        Assert.Equal(0, await db.VersionStatusChanges.CountAsync());
    }

    /// <summary>BR-002, NFR-011: what was valid when the version was made may be deactivated later; then neither submit nor publish accepts it.</summary>
    [DbFact]
    public async Task A_deactivated_instructor_or_hall_blocks_submit_and_publish()
    {
        foreach (var (instructorActive, hallActive, rule, count) in new[] { (false, true, "HC-009", 2), (true, false, "HC-028", 3) })
        {
            await using (var db = database.CreateContext())
            {
                await db.Instructors.Where(i => i.Id == instructorId).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsActive, instructorActive));
                await db.Halls.Where(h => h.Id == hallId).ExecuteUpdateAsync(s => s.SetProperty(h => h.IsActive, hallActive));
            }
            foreach (var (status, action) in new[] { (VersionStatus.Draft, "submit"), (VersionStatus.Approved, "publish") })
            {
                var id = await AddVersionAsync(status);
                var problem = await ReadAsync(await ActAsync("Admin", id, action), HttpStatusCode.UnprocessableEntity);
                Assert.Equal([rule], problem.GetProperty("ruleIds").EnumerateArray().Select(r => r.GetString()));
                Assert.Equal(count, problem.GetProperty("violations").GetArrayLength());
                Assert.Equal(status, await StatusAsync(id));
            }
        }
    }

    [DbFact]
    public async Task Publishing_supersedes_the_terms_previous_version_and_a_refused_publish_does_not()
    {
        var old = await AddVersionAsync(VersionStatus.Published, name: "Old");
        var bad = await AddVersionAsync(VersionStatus.Approved, clash: true, name: "Bad");
        await ReadAsync(await ActAsync("Admin", bad, "publish"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(VersionStatus.Published, await StatusAsync(old));

        var next = await AddVersionAsync(VersionStatus.Approved, name: "Next");
        var result = await ReadAsync(await ActAsync("Admin", next, "publish"), HttpStatusCode.OK);
        Assert.Equal(old, result.GetProperty("supersededVersionId").GetGuid());
        Assert.Equal((VersionStatus.Superseded, VersionStatus.Published), (await StatusAsync(old), await StatusAsync(next)));
        var history = await As("Admin").GetFromJsonAsync<JsonElement>($"/api/versions/{old}/history");
        var change = Assert.Single(history.EnumerateArray());
        Assert.Equal(("Published", "Superseded", "test"),
            (change.GetProperty("from").GetString(), change.GetProperty("to").GetString(), change.GetProperty("changedBy").GetString()));
    }

    [DbFact]
    public async Task The_database_refuses_a_second_published_version_in_a_term()
    {
        await AddVersionAsync(VersionStatus.Published);
        var e = await Assert.ThrowsAsync<DbUpdateException>(() => AddVersionAsync(VersionStatus.Published));
        Assert.Equal("ix_timetable_versions_term_id_published", Assert.IsType<PostgresException>(e.InnerException).ConstraintName);
    }

    [DbFact]
    public async Task Two_people_acting_at_once_give_one_change()
    {
        // Approve and return together: one wins, the other is refused (409, or 404 once the version is a Draft again).
        for (var i = 0; i < 5; i++)
        {
            var id = await AddVersionAsync(VersionStatus.UnderReview);
            var responses = await Task.WhenAll(ActAsync("Dean", id, "approve"), ActAsync("Dean", id, "return", "Sample comment"));
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, r => r.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound);
            await using var db = database.CreateContext();
            Assert.Equal(1, await db.VersionStatusChanges.CountAsync(c => c.VersionId == id));
        }

        // Two approved versions published together: both succeed one after the other, and one is left Published.
        var ids = new[] { await AddVersionAsync(VersionStatus.Approved), await AddVersionAsync(VersionStatus.Approved) };
        var published = await Task.WhenAll(ids.Select(id => ActAsync("Admin", id, "publish")));
        Assert.All(published, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal([VersionStatus.Published, VersionStatus.Superseded], new[] { await StatusAsync(ids[0]), await StatusAsync(ids[1]) }.Order());
    }

    [DbFact]
    public async Task Submit_waits_for_an_edit_in_progress_and_an_edit_waits_for_a_submit()
    {
        // An edit that creates a clash is being saved (its lock is held) while the version is submitted.
        var id = await AddVersionAsync();
        await using (var db = database.CreateContext())
        {
            await using var edit = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM timetable_versions WHERE id = {id} FOR SHARE");
            await db.Assignments.Where(a => a.VersionId == id && a.SectionId == sectionIds[1]).ExecuteUpdateAsync(s => s.SetProperty(a => a.StartSlot, 1));
            var submit = ActAsync("Admin", id, "submit");
            Assert.NotSame(submit, await Task.WhenAny(submit, Task.Delay(1000)));
            await edit.CommitAsync();
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await submit).StatusCode);
        }

        // The other way round: the version is submitted while a move and a lock change are on their way.
        var second = await AddVersionAsync();
        await using (var db = database.CreateContext())
        {
            await using var submit = await db.Database.BeginTransactionAsync();
            await db.TimetableVersions.Where(v => v.Id == second).ExecuteUpdateAsync(s => s.SetProperty(v => v.Status, VersionStatus.UnderReview));
            var url = $"/api/versions/{second}/assignments/{sectionIds[2]}";
            var move = As("Admin").PutAsJsonAsync(url, Move(4, instructorId));
            var locks = As("Admin").PutAsJsonAsync($"{url}/locks", new { lockTime = true, lockHall = true, lockInstructor = true });
            Assert.DoesNotContain(await Task.WhenAny(move, locks, Task.Delay(1000)), new Task[] { move, locks });
            await submit.CommitAsync();
            Assert.Equal(HttpStatusCode.Conflict, (await move).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await locks).StatusCode);
        }
        await using var after = database.CreateContext();
        Assert.Equal((3, false), await after.Assignments.Where(a => a.VersionId == second && a.SectionId == sectionIds[2])
            .Select(a => new ValueTuple<int, bool>(a.StartSlot, a.LockTime)).SingleAsync());
    }

    [DbFact]
    public async Task Each_role_sees_only_its_versions_on_every_read_endpoint()
    {
        var ids = new Dictionary<VersionStatus, Guid>();
        foreach (var s in Enum.GetValues<VersionStatus>()) ids[s] = await AddVersionAsync(s, name: $"Sample {s}");
        string[] reads = ["", "/assignments", "/evaluation", "/acceptance", "/export.xlsx", "/export.pdf", "/history"];
        string[] forViewers = ["", "/assignments"];
        var visible = new Dictionary<string, VersionStatus[]>
        {
            ["Admin"] = Enum.GetValues<VersionStatus>(),
            ["Dean"] = [VersionStatus.UnderReview, VersionStatus.Approved, VersionStatus.Published, VersionStatus.Superseded],
            ["Instructor"] = [VersionStatus.Published],
            ["Student"] = [VersionStatus.Published],
        };
        foreach (var (role, statuses) in visible)
        {
            var client = As(role);
            foreach (var url in new[] { "/api/versions", $"/api/versions?termId={termId}" })
                Assert.Equal(statuses.Select(s => ids[s]).Order(),
                    (await client.GetFromJsonAsync<JsonElement>(url)).EnumerateArray().Select(v => v.GetProperty("id").GetGuid()).Order());
            foreach (var (status, id) in ids)
            foreach (var read in reads)
            {
                var expected = role is "Instructor" or "Student" && !forViewers.Contains(read) ? HttpStatusCode.Forbidden
                    : statuses.Contains(status) ? HttpStatusCode.OK : HttpStatusCode.NotFound;
                using var response = await client.GetAsync($"/api/versions/{id}{read}");
                Assert.True(response.StatusCode == expected, $"{role} {status}{read}: {response.StatusCode}, expected {expected}.");
            }
        }
    }

    [DbFact]
    public async Task Instructor_and_student_can_show_the_published_timetable_without_internal_instructor_data()
    {
        var id = await AddVersionAsync(VersionStatus.Published);
        foreach (var role in new[] { "Instructor", "Student" })
        {
            var client = As(role);
            var names = await client.GetFromJsonAsync<JsonElement>("/api/instructor-names");
            var name = Assert.Single(names.EnumerateArray());
            Assert.Equal(["id", "name"], name.EnumerateObject().Select(p => p.Name));
            Assert.Equal((instructorId, InstructorName), (name.GetProperty("id").GetInt32(), name.GetProperty("name").GetString()));

            foreach (var url in new[] { "/api/terms", "/api/time-grid", "/api/halls", "/api/course-groups", "/api/versions", $"/api/versions/{id}", $"/api/versions/{id}/assignments" })
            {
                using var response = await client.GetAsync(url);
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"{role} {url}: {response.StatusCode}");
                var text = await response.Content.ReadAsStringAsync();
                foreach (var internalField in new[] { "rank", "prefer", "maxSections", "maxSubjects", "minSections", "eligib", "saturday", "penalt", "load", "violation", "unassigned" })
                    Assert.DoesNotContain(internalField, text, StringComparison.OrdinalIgnoreCase);
            }
            foreach (var url in new[] { "/api/instructors", $"/api/instructors?termId={termId}", $"/api/instructors/{instructorId}", $"/api/instructors/{instructorId}/eligibility?termId={termId}",
                         $"/api/offerings/{termId}", "/api/templates", "/api/clash-groups", "/api/runs", "/api/accounts" })
            {
                using var response = await client.GetAsync(url);
                Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{role} {url}: {response.StatusCode}");
            }
        }
    }

    [DbFact]
    public async Task The_imported_draft_cannot_be_submitted_but_its_copy_can()
    {
        // No hard violations, so only D-54 stops it.
        var imported = await AddVersionAsync(origin: VersionOrigin.Import);
        var problem = await ReadAsync(await ActAsync("Admin", imported, "submit"), HttpStatusCode.Conflict);
        Assert.Contains("Use 'Copy as Manual draft' and submit the copy.", problem.GetProperty("detail").GetString());
        Assert.Equal(VersionStatus.Draft, await StatusAsync(imported));

        var copy = await ReadAsync(await As("Admin").PostAsync($"/api/versions/{imported}/copy", null), HttpStatusCode.Created);
        await ReadAsync(await ActAsync("Admin", copy.GetProperty("id").GetGuid(), "submit"), HttpStatusCode.OK);
    }

    [DbFact]
    public async Task A_section_added_to_the_offering_later_blocks_submit_as_not_scheduled()
    {
        var id = await AddVersionAsync();
        int added;
        await using (var db = database.CreateContext())
        {
            var section = new Section { OfferingId = await db.Offerings.Select(o => o.Id).SingleAsync(), Number = 4 };
            db.Add(section);
            await db.SaveChangesAsync();
            added = section.Id;
        }
        var problem = await ReadAsync(await ActAsync("Admin", id, "submit"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(["HC-008"], problem.GetProperty("ruleIds").EnumerateArray().Select(r => r.GetString()));
        var violation = Assert.Single(problem.GetProperty("violations").EnumerateArray());
        Assert.Equal("Sample 4 is not scheduled", violation.GetProperty("message").GetString());
        Assert.Equal(added, Assert.Single(violation.GetProperty("sectionIds").EnumerateArray()).GetInt32());
        Assert.Equal(VersionStatus.Draft, await StatusAsync(id));
    }

    /// <summary>
    /// The way forward for a section added after a version was made (FR-034, HC-008, HC-014): a run from that version
    /// schedules every offered section, keeps the locks, and its result can be submitted.
    /// </summary>
    [DbFact]
    public async Task A_run_from_a_version_that_lacks_a_new_section_schedules_it_and_keeps_the_locks()
    {
        var id = await AddVersionAsync();
        // Lock section 2 in slot 5, which the instructor does not prefer: without the lock the run would move it.
        var move = await As("Admin").PutAsJsonAsync($"/api/versions/{id}/assignments/{sectionIds[1]}",
            new { dayPatternId = 2, startSlot = 5, hallId, instructorId, lockTime = true, lockHall = true, lockInstructor = true });
        Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        int added;
        await using (var db = database.CreateContext())
        {
            var section = new Section { OfferingId = await db.Offerings.Select(o => o.Id).SingleAsync(), Number = 4 };
            db.Add(section);
            await db.SaveChangesAsync();
            added = section.Id;
        }
        await ReadAsync(await ActAsync("Admin", id, "submit"), HttpStatusCode.UnprocessableEntity);   // HC-008

        var client = As("Admin");
        var run = await ReadAsync(await client.PostAsJsonAsync("/api/runs",
            new { termId, engine = "Genetic", baseVersionId = id, timeLimitSeconds = 4, workers = 2, seed = 1 }), HttpStatusCode.Accepted);
        var url = $"/api/runs/{run.GetProperty("id").GetGuid()}";
        for (var i = 0; i < 120 && run.GetProperty("status").GetString() is "Queued" or "Running"; i++)
        {
            await Task.Delay(250);
            run = await client.GetFromJsonAsync<JsonElement>(url);
        }
        Assert.True(run.GetProperty("status").GetString() == "Completed", run.ToString());
        var result = run.GetProperty("resultVersionId").GetGuid();

        await using (var db = database.CreateContext())
        {
            var assignments = await db.Assignments.AsNoTracking().Where(a => a.VersionId == result).ToDictionaryAsync(a => a.SectionId);
            Assert.Equal(sectionIds.Append(added).Order(), assignments.Keys.Order());
            var locked = assignments[sectionIds[1]];
            Assert.Equal((2, 5, (int?)hallId, (int?)instructorId), (locked.DayPatternId, locked.StartSlot, locked.HallId, locked.InstructorId));
            Assert.True(locked is { LockTime: true, LockHall: true, LockInstructor: true });
            Assert.DoesNotContain(assignments.Values, a => a.SectionId != locked.SectionId && (a.LockTime || a.LockHall || a.LockInstructor));
        }
        await ReadAsync(await ActAsync("Admin", result, "submit"), HttpStatusCode.OK);
    }

    /// <summary>D-57: export and internal figures, per role, on a Draft and on the Published version.</summary>
    [DbTheory]
    [InlineData("Admin", HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK)]
    [InlineData("Dean", HttpStatusCode.NotFound, HttpStatusCode.OK, HttpStatusCode.OK)]
    [InlineData("Instructor", HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [InlineData("Student", HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    public async Task Export_and_internal_figures_by_role(string role, HttpStatusCode onDraft, HttpStatusCode onPublished, HttpStatusCode onLoads)
    {
        var draft = await AddVersionAsync();
        var published = await AddVersionAsync(VersionStatus.Published);
        var expected = new List<(string Url, HttpStatusCode Status)>
        {
            ("/api/instructors", onLoads), ($"/api/instructors?termId={termId}", onLoads), ($"/api/instructors/{instructorId}", onLoads),
        };
        foreach (var read in new[] { "export.xlsx", "export.pdf", "evaluation", "acceptance" })
        {
            expected.Add(($"/api/versions/{draft}/{read}", onDraft));
            expected.Add(($"/api/versions/{published}/{read}", onPublished));
        }
        var client = As(role);
        foreach (var (url, status) in expected)
        {
            using var response = await client.GetAsync(url);
            Assert.True(response.StatusCode == status, $"{role} {url}: {response.StatusCode}, expected {status}.");
        }
    }

    private object Move(int startSlot, int? instructor) =>
        new { dayPatternId = 1, startSlot, hallId, instructorId = instructor, lockTime = false, lockHall = false, lockInstructor = false };
}
