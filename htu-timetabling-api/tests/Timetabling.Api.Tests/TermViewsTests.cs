using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;

namespace Timetabling.Api.Tests;

/// <summary>What the Dean compares (D-60) and the published timetable by program and year (D-62), per role, on sample data.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class TermViewsTests(TestDatabase database) : IAsyncLifetime
{
    private TestApiFactory? factory;
    private int termId;
    private int courseId;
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
        var notOffered = new CourseGroup { Label = "Not offered", Title = "Not offered course", SectionLimit = 24 };
        var instructor = new Instructor { Name = "Sample instructor", Rank = Rank.AssistantProfessor };
        db.AddRange(term, course, notOffered, instructor);
        // Fall 2026: year 1 follows the 2026 plan and year 2 the 2022 plan (D-12).
        db.AddRange(
            new ClashGroup { Name = "2026-CS-Y1", Program = StudyProgram.CS, Plan = PlanVersion.Plan2026, YearLevel = 1, Courses = [course, notOffered] },
            new ClashGroup { Name = "2022-CS-Y1", Program = StudyProgram.CS, Plan = PlanVersion.Plan2022, YearLevel = 1, Courses = [course] },
            new ClashGroup { Name = "2022-CYS-Y2", Program = StudyProgram.CYS, Plan = PlanVersion.Plan2022, YearLevel = 2, Courses = [course] },
            new ClashGroup { Name = "2022-CS-Y3", Program = StudyProgram.CS, Plan = PlanVersion.Plan2022, YearLevel = 3, Courses = [notOffered] });
        await db.SaveChangesAsync();
        db.Add(new Eligibility { InstructorId = instructor.Id, CourseGroupId = course.Id, Source = EligibilitySource.Ticked, TermId = term.Id });
        db.Add(new InstructorPreference { InstructorId = instructor.Id, TermId = term.Id, PreferredSlots = [1] });
        var offering = new Offering { TermId = term.Id, CourseGroupId = course.Id, Sections = [new() { Number = 1 }, new() { Number = 2 }, new() { Number = 3 }] };
        db.Add(offering);
        await db.SaveChangesAsync();
        (termId, courseId, instructorId) = (term.Id, course.Id, instructor.Id);
        sectionIds = offering.Sections.OrderBy(s => s.Number).Select(s => s.Id).ToArray();
        hallId = await db.Halls.Where(h => !h.HasComputers && h.Capacity >= 24).OrderBy(h => h.Id).Select(h => h.Id).FirstAsync();
    }

    public async Task DisposeAsync()
    {
        if (factory is null) return;
        await factory.DisposeAsync();
        await database.ResetAsync();
    }

    /// <summary>Sections 1 and 2 share hall, time and instructor (one HC-001, one HC-002); section 3 has no instructor.</summary>
    private async Task<Guid> AddVersionAsync(VersionStatus status, VersionOrigin origin = VersionOrigin.Manual)
    {
        await using var db = database.CreateContext();
        var version = new TimetableVersion
        {
            Id = Guid.NewGuid(), TermId = termId, Name = $"Secret name {origin} {status}", Status = status, Origin = origin, CreatedAt = DateTimeOffset.UtcNow,
            Assignments =
            [
                new() { SectionId = sectionIds[0], DayPatternId = 1, StartSlot = 1, HallId = hallId, InstructorId = instructorId },
                new() { SectionId = sectionIds[1], DayPatternId = 1, StartSlot = 1, HallId = hallId, InstructorId = instructorId },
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

    private async Task<string> GetAsync(string role, string url, HttpStatusCode expected)
    {
        using var response = await As(role).GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{role} {url}: {response.StatusCode}, expected {expected}. {text}");
        return text;
    }

    /// <summary>D-60: no runs, no drafts; the imported draft gives its A1–A6 but can't be opened.</summary>
    [DbFact]
    public async Task The_dean_compares_visible_versions_and_the_baseline_figures_only()
    {
        var imported = await AddVersionAsync(VersionStatus.Draft, VersionOrigin.Import);
        var draft = await AddVersionAsync(VersionStatus.Draft);

        await GetAsync("Dean", "/api/runs", HttpStatusCode.Forbidden);
        await GetAsync("Dean", $"/api/runs/{Guid.NewGuid()}", HttpStatusCode.Forbidden);
        // Nothing submitted yet: an empty list, so the page can say so.
        Assert.Equal("[]", await GetAsync("Dean", $"/api/versions?termId={termId}", HttpStatusCode.OK));

        var submitted = await AddVersionAsync(VersionStatus.UnderReview);
        var list = JsonDocument.Parse(await GetAsync("Dean", $"/api/versions?termId={termId}", HttpStatusCode.OK)).RootElement;
        Assert.Equal(submitted, Assert.Single(list.EnumerateArray()).GetProperty("id").GetGuid());
        await GetAsync("Dean", $"/api/versions/{submitted}/acceptance", HttpStatusCode.OK);
        foreach (var hidden in new[] { imported, draft })
        foreach (var read in new[] { "", "/assignments", "/evaluation", "/acceptance", "/export.xlsx", "/export.pdf", "/history" })
            await GetAsync("Dean", $"/api/versions/{hidden}{read}", HttpStatusCode.NotFound);

        var text = await GetAsync("Dean", $"/api/terms/{termId}/baseline", HttpStatusCode.OK);
        Assert.DoesNotContain(imported.ToString(), text);
        Assert.DoesNotContain("Secret name", text);
        var baseline = JsonDocument.Parse(text).RootElement;
        Assert.Equal(["label", "figures"], baseline.EnumerateObject().Select(p => p.Name));
        Assert.Equal("Imported manual draft", baseline.GetProperty("label").GetString());
        var f = baseline.GetProperty("figures");
        Assert.All(f.EnumerateObject(), p => Assert.Matches("^a[1-6]", p.Name));
        Assert.Equal((2, 1, 2, 2, 0, 1), (f.GetProperty("a1HardViolations").GetInt32(), f.GetProperty("a2DoubleBookings").GetInt32(),
            f.GetProperty("a3SectionsWithPreference").GetInt32(), f.GetProperty("a3SectionsInPreferredSlot").GetInt32(),
            f.GetProperty("a4SaturdayBreaches").GetInt32(), f.GetProperty("a5Unassigned").GetInt32()));
        Assert.Equal(JsonValueKind.Null, f.GetProperty("a6RunSeconds").ValueKind);

        // Same figures as the Admin's acceptance endpoint gives for that version.
        var acceptance = JsonDocument.Parse(await GetAsync("Admin", $"/api/versions/{imported}/acceptance", HttpStatusCode.OK)).RootElement;
        Assert.All(f.EnumerateObject(), p => Assert.Equal(acceptance.GetProperty(p.Name).GetRawText(), p.Value.GetRawText()));
    }

    /// <summary>§19.1 A4, SC-002: nobody answered 'No' to Saturday, so A4 has nothing to count (0), on both endpoints (D-60).</summary>
    [DbFact]
    public async Task A4_instructors_no_saturday_is_zero_when_nobody_said_no()
    {
        var imported = await AddVersionAsync(VersionStatus.Draft, VersionOrigin.Import);
        var a = JsonDocument.Parse(await GetAsync("Admin", $"/api/versions/{imported}/acceptance", HttpStatusCode.OK)).RootElement;
        Assert.Equal(0, a.GetProperty("a4InstructorsNoSaturday").GetInt32());
        var f = JsonDocument.Parse(await GetAsync("Dean", $"/api/terms/{termId}/baseline", HttpStatusCode.OK)).RootElement.GetProperty("figures");
        Assert.Equal(0, f.GetProperty("a4InstructorsNoSaturday").GetInt32());
    }

    /// <summary>
    /// §19.1 A4, SC-002: the count is the term's active instructors who answered 'No' — the evaluator's set. An inactive
    /// instructor and a 'No' given for another term are left out; a 'Yes' is not counted.
    /// </summary>
    [DbFact]
    public async Task A4_instructors_no_saturday_counts_the_terms_active_no_answers()
    {
        await using (var db = database.CreateContext())
        {
            var other = new Term { Name = "Other term", Kind = TermKind.Spring, AcademicYearStart = 2026 };
            var no1 = new Instructor { Name = "Sample no 1", Rank = Rank.Lecturer };
            var no2 = new Instructor { Name = "Sample no 2", Rank = Rank.Lecturer };
            var yes = new Instructor { Name = "Sample yes", Rank = Rank.Lecturer };
            var inactive = new Instructor { Name = "Sample inactive no", Rank = Rank.Lecturer, IsActive = false };
            var otherTerm = new Instructor { Name = "Sample no elsewhere", Rank = Rank.Lecturer };
            db.AddRange(other, no1, no2, yes, inactive, otherTerm);
            await db.SaveChangesAsync();
            db.AddRange(
                new InstructorPreference { InstructorId = no1.Id, TermId = termId, PreferredSlots = [1], OkWithSaturday = false },
                new InstructorPreference { InstructorId = no2.Id, TermId = termId, PreferredSlots = [2], OkWithSaturday = false },
                new InstructorPreference { InstructorId = yes.Id, TermId = termId, PreferredSlots = [1], OkWithSaturday = true },
                new InstructorPreference { InstructorId = inactive.Id, TermId = termId, PreferredSlots = [1], OkWithSaturday = false },
                new InstructorPreference { InstructorId = otherTerm.Id, TermId = other.Id, PreferredSlots = [1], OkWithSaturday = false });
            await db.SaveChangesAsync();
        }
        var imported = await AddVersionAsync(VersionStatus.Draft, VersionOrigin.Import);

        var a = JsonDocument.Parse(await GetAsync("Admin", $"/api/versions/{imported}/acceptance", HttpStatusCode.OK)).RootElement;
        Assert.Equal(2, a.GetProperty("a4InstructorsNoSaturday").GetInt32());
        Assert.Equal(0, a.GetProperty("a4SaturdayBreaches").GetInt32());   // nobody of them teaches here: still nothing breached
        var f = JsonDocument.Parse(await GetAsync("Dean", $"/api/terms/{termId}/baseline", HttpStatusCode.OK)).RootElement.GetProperty("figures");
        Assert.Equal(2, f.GetProperty("a4InstructorsNoSaturday").GetInt32());
    }

    [DbTheory]
    [InlineData("Admin", HttpStatusCode.OK)]
    [InlineData("Dean", HttpStatusCode.OK)]
    [InlineData("Instructor", HttpStatusCode.Forbidden)]
    [InlineData("Student", HttpStatusCode.Forbidden)]
    [InlineData("none", HttpStatusCode.Unauthorized)]
    public async Task Baseline_by_role(string role, HttpStatusCode expected)
    {
        // Another draft is never the baseline.
        await AddVersionAsync(VersionStatus.Draft);
        var url = $"/api/terms/{termId}/baseline";
        await GetAsync(role, url, expected == HttpStatusCode.OK ? HttpStatusCode.NotFound : expected);
        await AddVersionAsync(VersionStatus.Draft, VersionOrigin.Import);
        await GetAsync(role, url, expected);
        if (expected == HttpStatusCode.OK) await GetAsync(role, url + "?templateId=999999", HttpStatusCode.NotFound);
    }

    /// <summary>D-62: every role gets the same names and courses, and 404 unless the term has a Published version.</summary>
    [DbTheory]
    [InlineData("Admin")]
    [InlineData("Dean")]
    [InlineData("Instructor")]
    [InlineData("Student")]
    public async Task Published_groups_by_role(string role)
    {
        var url = $"/api/terms/{termId}/published-groups";
        foreach (var status in Enum.GetValues<VersionStatus>().Where(s => s != VersionStatus.Published)) await AddVersionAsync(status);
        await GetAsync(role, url, HttpStatusCode.NotFound);
        await GetAsync(role, "/api/terms/999999/published-groups", HttpStatusCode.NotFound);

        await AddVersionAsync(VersionStatus.Published);
        // The whole answer: active groups only (D-12), scheduled courses only, and no other field.
        var courses = $$"""[{"courseGroupId":{{courseId}},"label":"Sample","title":"Sample course"}]""";
        Assert.Equal(
            $$"""[{"name":"2026-CS-Y1","program":"CS","yearLevel":1,"plan":"Plan2026","courses":{{courses}}},{"name":"2022-CYS-Y2","program":"CYS","yearLevel":2,"plan":"Plan2022","courses":{{courses}}}]""",
            await GetAsync(role, url, HttpStatusCode.OK));
        // The clash-group list itself stays internal.
        await GetAsync(role, "/api/clash-groups", role is "Admin" or "Dean" ? HttpStatusCode.OK : HttpStatusCode.Forbidden);
    }

    [DbFact]
    public async Task Published_groups_need_a_login() =>
        await GetAsync("none", $"/api/terms/{termId}/published-groups", HttpStatusCode.Unauthorized);
}
