using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Identity;
using Eligibility = Timetabling.Domain.Entities.Eligibility;

namespace Timetabling.Api.Tests;

/// <summary>
/// Time to feasible (RPT-009): a run started from the app (FR-060) and one saved by the <c>solve</c> command both record
/// the solver's own time to its first timetable without hard violations, on the clock of the wall time (NFR-002). The
/// version shows it like <c>runSeconds</c>: to the administrator and the Dean only (D-57); an imported version has none.
/// On sample data: one course with three sections. Each test starts from an empty database and empties it at the end.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class TimeToFeasibleTests(TestDatabase database) : IAsyncLifetime
{
    private const string TermName = "Sample term 2026/27";
    private TestApiFactory? factory;
    private int termId;
    private Guid importedId;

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
        var imported = new TimetableVersion
        {
            Id = Guid.NewGuid(), TermId = term.Id, Name = "Sample data: imported draft", Origin = VersionOrigin.Import, CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Add(imported);
        await db.SaveChangesAsync();
        (termId, importedId) = (term.Id, imported.Id);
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

    private async Task<JsonElement> VersionAsync(string role, Guid id) =>
        (await As(role).GetFromJsonAsync<JsonElement>($"/api/versions?termId={termId}")).EnumerateArray().Single(v => v.GetProperty("id").GetGuid() == id);

    /// <summary>Checks the run's figure and the version's copy of it, then publishes the version for the viewer roles.</summary>
    private async Task CheckAsync(Guid runId)
    {
        var run = await As(AppRoles.Admin).GetFromJsonAsync<JsonElement>($"/api/runs/{runId}");
        Assert.True(run.GetProperty("status").GetString() == "Completed", run.ToString());
        var wall = run.GetProperty("wallSeconds").GetDouble();
        var first = run.GetProperty("firstFeasibleSeconds").GetDouble();   // RPT-009
        Assert.InRange(first, 0, wall);
        var versionId = run.GetProperty("resultVersionId").GetGuid();

        foreach (var role in new[] { AppRoles.Admin, AppRoles.Dean })
        {
            if (role == AppRoles.Dean) await PublishAsync(versionId);
            var version = await VersionAsync(role, versionId);
            Assert.Equal(first, version.GetProperty("firstFeasibleSeconds").GetDouble(), 6);
            Assert.Equal(wall, version.GetProperty("runSeconds").GetDouble(), 6);
        }
        foreach (var role in new[] { AppRoles.Instructor, AppRoles.Student })   // D-57: no run figures
        {
            var version = await VersionAsync(role, versionId);
            Assert.Equal(JsonValueKind.Null, version.GetProperty("firstFeasibleSeconds").ValueKind);
            Assert.Equal(JsonValueKind.Null, version.GetProperty("runSeconds").ValueKind);
        }

        var imported = await VersionAsync(AppRoles.Admin, importedId);
        Assert.Equal(JsonValueKind.Null, imported.GetProperty("firstFeasibleSeconds").ValueKind);   // no run, no figure
    }

    private async Task PublishAsync(Guid versionId)
    {
        await using var db = database.CreateContext();
        await db.TimetableVersions.Where(v => v.Id == versionId).ExecuteUpdateAsync(s => s.SetProperty(v => v.Status, VersionStatus.Published));
    }

    [DbTheory]
    [InlineData("CpSat")]
    [InlineData("Genetic")]
    public async Task A_run_from_the_app_records_its_time_to_feasible(string engine)
    {
        var admin = As(AppRoles.Admin);
        var response = await admin.PostAsJsonAsync("/api/runs", new { termId, engine, timeLimitSeconds = 3, workers = 2, seed = 1 });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline &&
               (await admin.GetFromJsonAsync<JsonElement>($"/api/runs/{id}")).GetProperty("status").GetString() is "Queued" or "Running")
            await Task.Delay(200);
        await CheckAsync(id);
    }

    [DbTheory]
    [InlineData("cpsat")]
    [InlineData("ga")]
    public async Task A_run_of_the_solve_command_records_its_time_to_feasible(string engine)
    {
        Assert.Equal(0, await SolveCommand.RunAsync(factory!.Services, TermName, seconds: 3, workers: 2, seed: 1, engine));
        await using var db = database.CreateContext();
        var runId = await db.Runs.Where(r => r.TermId == termId).Select(r => r.Id).SingleAsync();
        await CheckAsync(runId);
    }
}
