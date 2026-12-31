using System.Net.Http.Json;
using System.Text.Json;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Identity;

namespace Timetabling.Api.Tests;

/// <summary>
/// Instructors and students don't see how a version was made (D-77, question Q3 of the rights table, NFR-008): on the
/// version list, one version and its assignments, the name is "&lt;term&gt; timetable", the run and copied-from IDs are
/// null and the locks are false. The run figures were already hidden from them (D-57). The administrator and the Dean
/// see the real values. On sample data: one published version with a run, a copy source and locked sections.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class VersionDetailsVisibilityTests(TestDatabase database) : IAsyncLifetime
{
    private const string TermName = "Sample term 2026/27";
    private const string RealName = "Sample data: CP-SAT seed 7, default template";
    private TestApiFactory? factory;
    private int termId;
    private Guid versionId, runId, sourceId;

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(TestDatabase.ConnectionString)) return;
        await database.ResetAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        factory = new TestApiFactory();

        await using var db = database.CreateContext();
        var term = new Term { Name = TermName, Kind = TermKind.Fall, AcademicYearStart = 2026 };
        var course = new CourseGroup { Label = "T SCI", Title = "Sample course", SectionLimit = 24 };
        db.AddRange(term, course);
        await db.SaveChangesAsync();
        var offering = new Offering { TermId = term.Id, CourseGroupId = course.Id, Sections = [new() { Number = 1 }, new() { Number = 2 }] };
        db.Add(offering);
        var pattern = db.DayPatterns.First().Id;
        var source = new TimetableVersion
        {
            Id = Guid.NewGuid(), TermId = term.Id, Name = "Sample data: imported draft", Origin = VersionOrigin.Import, CreatedAt = DateTimeOffset.UtcNow,
        };
        var run = new Run
        {
            Id = Guid.NewGuid(), TermId = term.Id, Engine = RunEngine.CpSat, TimeLimitSeconds = 10, Workers = 1, Seed = 7,
            Status = RunStatus.Completed, CreatedAt = DateTimeOffset.UtcNow, WallSeconds = 4.5, FirstFeasibleSeconds = 1.5,
        };
        db.AddRange(source, run);
        await db.SaveChangesAsync();
        var version = new TimetableVersion
        {
            Id = Guid.NewGuid(), TermId = term.Id, Name = RealName, Origin = VersionOrigin.CpSat, Status = VersionStatus.Published,
            CreatedAt = DateTimeOffset.UtcNow, RunId = run.Id, CopiedFromVersionId = source.Id,
            Assignments =
            [
                new() { Section = offering.Sections[0], DayPatternId = pattern, StartSlot = 1, LockTime = true, LockHall = true, LockInstructor = true },
                new() { Section = offering.Sections[1], DayPatternId = pattern, StartSlot = 2, LockTime = true },
            ],
        };
        db.Add(version);
        await db.SaveChangesAsync();
        (termId, versionId, runId, sourceId) = (term.Id, version.Id, run.Id, source.Id);
    }

    public async Task DisposeAsync()
    {
        if (factory is null) return;
        await factory.DisposeAsync();
        await database.ResetAsync();
    }

    private HttpClient As(string role)
    {
        var client = factory!.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, role);
        return client;
    }

    [DbTheory]
    [InlineData(AppRoles.Instructor)]
    [InlineData(AppRoles.Student)]
    public async Task Instructors_and_students_see_a_neutral_name_no_ids_and_no_locks(string role)
    {
        var client = As(role);
        var listed = (await client.GetFromJsonAsync<JsonElement>($"/api/versions?termId={termId}")).EnumerateArray().Single();
        var one = await client.GetFromJsonAsync<JsonElement>($"/api/versions/{versionId}");
        foreach (var v in new[] { listed, one })
        {
            Assert.Equal(versionId, v.GetProperty("id").GetGuid());
            Assert.Equal($"{TermName} timetable", v.GetProperty("name").GetString());
            foreach (var field in new[] { "runId", "copiedFromVersionId", "runSeconds", "firstFeasibleSeconds" })   // D-77, D-57
                Assert.True(v.GetProperty(field).ValueKind == JsonValueKind.Null, $"{role} sees {field}");
        }

        var assignments = (await client.GetFromJsonAsync<JsonElement>($"/api/versions/{versionId}/assignments")).EnumerateArray().ToList();
        Assert.Equal(2, assignments.Count);
        Assert.All(assignments, a =>
        {
            foreach (var field in new[] { "lockTime", "lockHall", "lockInstructor" })
                Assert.False(a.GetProperty(field).GetBoolean(), $"{role} sees {field}");
        });
    }

    [DbTheory]
    [InlineData(AppRoles.Admin)]
    [InlineData(AppRoles.Dean)]
    public async Task The_administrator_and_the_dean_see_the_real_values(string role)
    {
        var client = As(role);
        var listed = (await client.GetFromJsonAsync<JsonElement>($"/api/versions?termId={termId}")).EnumerateArray()
            .Single(v => v.GetProperty("id").GetGuid() == versionId);
        var one = await client.GetFromJsonAsync<JsonElement>($"/api/versions/{versionId}");
        foreach (var v in new[] { listed, one })
        {
            Assert.Equal(RealName, v.GetProperty("name").GetString());
            Assert.Equal(runId, v.GetProperty("runId").GetGuid());
            Assert.Equal(sourceId, v.GetProperty("copiedFromVersionId").GetGuid());
            Assert.Equal(4.5, v.GetProperty("runSeconds").GetDouble(), 6);
            Assert.Equal(1.5, v.GetProperty("firstFeasibleSeconds").GetDouble(), 6);
        }

        var assignments = (await client.GetFromJsonAsync<JsonElement>($"/api/versions/{versionId}/assignments")).EnumerateArray()
            .OrderBy(a => a.GetProperty("sectionNumber").GetInt32()).ToList();
        Assert.Equal([true, true, true], new[] { "lockTime", "lockHall", "lockInstructor" }.Select(f => assignments[0].GetProperty(f).GetBoolean()));
        Assert.Equal([true, false, false], new[] { "lockTime", "lockHall", "lockInstructor" }.Select(f => assignments[1].GetProperty(f).GetBoolean()));
    }
}
