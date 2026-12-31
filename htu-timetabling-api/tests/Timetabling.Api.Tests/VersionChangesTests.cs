using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Tests.Import;
using Timetabling.Domain;
using Timetabling.Infrastructure.Import;

namespace Timetabling.Api.Tests;

/// <summary>
/// 'Re-optimise from this version' with minimal change through the API (SC-013, D-59, FR-034): the weight of
/// <c>POST /api/runs</c>, its default and validation, and <c>GET /api/versions/{id}/changes</c>.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class VersionChangesTests(TestDatabase database)
{
    private async Task<(WebApplicationFactory<Program> Factory, HttpClient Client, int TermId, Guid ImportId)> StartAsync()
    {
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!;
        await new SourceDataImporter(database.CreateContext).ImportAsync(dir);
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        await using var db = database.CreateContext();
        var termId = await db.Terms.Where(t => t.Name == "Fall 2026/27").Select(t => t.Id).SingleAsync();
        var importId = await db.TimetableVersions.Where(v => v.TermId == termId && v.Origin == VersionOrigin.Import).Select(v => v.Id).FirstAsync();
        var factory = new TestApiFactory();
        return (factory, factory.CreateClient(), termId, importId);
    }

    private static async Task<JsonElement> RunAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/runs", body);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        var run = await response.Content.ReadFromJsonAsync<JsonElement>();
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (run.GetProperty("status").GetString() is "Queued" or "Running" && DateTime.UtcNow < deadline)
        {
            await Task.Delay(300);
            run = await client.GetFromJsonAsync<JsonElement>($"/api/runs/{run.GetProperty("id").GetGuid()}");
        }
        Assert.True(run.GetProperty("status").GetString() == "Completed", run.ToString());
        return run;
    }

    [DbFact]
    public async Task A_run_from_a_version_stores_its_weight_and_its_version_reports_the_changes()
    {
        var (factory, client, termId, importId) = await StartAsync();
        using var app = factory;
        var run = await RunAsync(client, new { termId, engine = "Genetic", baseVersionId = importId, changeWeight = 700, timeLimitSeconds = 8, workers = 4 });
        Assert.Equal(700, run.GetProperty("changeWeight").GetInt32());
        var versionId = run.GetProperty("resultVersionId").GetGuid();

        var c = await client.GetFromJsonAsync<JsonElement>($"/api/versions/{versionId}/changes");
        Assert.Equal(importId, c.GetProperty("baseVersionId").GetGuid());
        Assert.Equal(run.GetProperty("id").GetGuid(), c.GetProperty("runId").GetGuid());
        Assert.Equal(700, c.GetProperty("changeWeight").GetInt32());

        // Counted here by hand from the saved assignments, not with the solver's code.
        await using var db = database.CreateContext();
        var pairs = await db.Assignments.Where(a => a.VersionId == importId)
            .Join(db.Assignments.Where(b => b.VersionId == versionId), a => a.SectionId, b => b.SectionId, (a, b) => new { a, b }).ToListAsync();
        Assert.Equal(149, pairs.Count);
        var online = await db.Offerings.Where(o => o.CourseGroup!.IsOnline).SelectMany(o => o.Sections).Select(s => s.Id).ToListAsync();   // their hall is ignored (D-68)
        int time = pairs.Count(p => (p.a.DayPatternId, p.a.StartSlot) != (p.b.DayPatternId, p.b.StartSlot)),
            hall = pairs.Count(p => p.a.HallId != null && p.a.HallId != p.b.HallId && !online.Contains(p.a.SectionId)),
            instructor = pairs.Count(p => p.a.InstructorId != null && p.a.InstructorId != p.b.InstructorId);
        Assert.Equal((time + hall + instructor, time, hall, instructor),
            (c.GetProperty("total").GetInt32(), c.GetProperty("time").GetInt32(), c.GetProperty("hall").GetInt32(), c.GetProperty("instructor").GetInt32()));
        Assert.True(time + hall + instructor > 0);   // the manual draft breaks hard rules, so something must move

        Assert.NotEqual(JsonValueKind.Null, c.GetProperty("baseVersionName").ValueKind);

        // The Dean sees the counts of a version under review, but not the name of its Draft starting version (D-51).
        await db.TimetableVersions.Where(v => v.Id == versionId).ExecuteUpdateAsync(s => s.SetProperty(v => v.Status, VersionStatus.UnderReview));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/versions/{versionId}/changes");
        request.Headers.Add(TestAuthHandler.RoleHeader, "Dean");
        var dean = await (await client.SendAsync(request)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, dean.GetProperty("baseVersionName").ValueKind);
        Assert.Equal(time + hall + instructor, dean.GetProperty("total").GetInt32());

        // The run's objective = the version's own score + the cost of the changes.
        var a = await client.GetFromJsonAsync<JsonElement>($"/api/versions/{versionId}/acceptance");
        Assert.Equal(0, a.GetProperty("a1HardViolations").GetInt32());
        Assert.Equal(run.GetProperty("objective").GetInt64(),
            a.GetProperty("softPenalty").GetInt64() + 1_000_000L * a.GetProperty("a5Unassigned").GetInt32() + 700L * (time + hall + instructor));
    }

    [DbFact]
    public async Task The_weight_is_500_by_default_and_normal_runs_have_none()
    {
        var (factory, client, termId, importId) = await StartAsync();
        using var app = factory;
        Assert.Equal(500, (await RunAsync(client, new { termId, engine = "Genetic", baseVersionId = importId, timeLimitSeconds = 4, workers = 4 }))
            .GetProperty("changeWeight").GetInt32());

        var normal = await RunAsync(client, new { termId, engine = "Genetic", timeLimitSeconds = 4, workers = 4 });
        Assert.Equal(JsonValueKind.Null, normal.GetProperty("changeWeight").ValueKind);
        // A normal run, and the imported draft, have no starting version to compare with.
        foreach (var id in new[] { normal.GetProperty("resultVersionId").GetGuid(), importId })
        {
            var response = await client.GetAsync($"/api/versions/{id}/changes");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Contains("Re-optimise from this version", await response.Content.ReadAsStringAsync());
        }
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/versions/{Guid.NewGuid()}/changes")).StatusCode);
    }

    [DbFact]
    public async Task A_weight_without_a_starting_version_or_out_of_range_is_refused()
    {
        var (factory, client, termId, importId) = await StartAsync();
        using var app = factory;
        foreach (var body in new object[]
                 {
                     new { termId, engine = "Genetic", changeWeight = 500 },
                     new { termId, engine = "Genetic", baseVersionId = importId, changeWeight = -1 },
                     new { termId, engine = "Genetic", baseVersionId = importId, changeWeight = 10_001 },
                 })
        {
            var response = await client.PostAsJsonAsync("/api/runs", body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("ChangeWeight", out _));
        }
    }

    [DbTheory]
    [InlineData("Dean", HttpStatusCode.NotFound)]        // a Draft is not visible to the Dean (D-51)
    [InlineData("Instructor", HttpStatusCode.Forbidden)]
    [InlineData("Student", HttpStatusCode.Forbidden)]
    [InlineData("none", HttpStatusCode.Unauthorized)]
    public async Task Other_roles_do_not_see_the_changes_of_a_draft(string role, HttpStatusCode expected)
    {
        var (factory, client, _, importId) = await StartAsync();
        using var app = factory;
        client.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, role);
        Assert.Equal(expected, (await client.GetAsync($"/api/versions/{importId}/changes")).StatusCode);
    }
}
