using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Tests.Import;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Import;

namespace Timetabling.Api.Tests;

/// <summary>
/// The command-line <c>solve</c> (D-35, RPT-009) saves each result with a completed run record, the same as
/// <c>POST /api/runs</c> (FR-060). So the version's A6 (§19.1, NFR-002) is that run's measured wall time, and the run
/// shows on the Runs page with its solver, seed, limit and template.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class SolveCommandTests(TestDatabase database)
{
    [DbFact]
    public async Task A_version_saved_by_the_solve_command_reports_its_run_time_as_A6()
    {
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!;
        await new SourceDataImporter(database.CreateContext).ImportAsync(dir);
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        using var factory = new TestApiFactory();
        var client = factory.CreateClient();
        await using var db = database.CreateContext();
        var termId = await db.Terms.Where(t => t.Name == "Fall 2026/27").Select(t => t.Id).SingleAsync();
        var before = await db.TimetableVersions.Select(v => v.Id).ToListAsync();

        // GA with a 3 s limit: CP-SAT needs longer on the full Fall instance (see RunsEndpointsTests).
        Assert.Equal(0, await SolveCommand.RunAsync(factory.Services, "Fall 2026/27", seconds: 3, workers: 2, seed: 7, engine: "ga"));

        var saved = await db.TimetableVersions.AsNoTracking().Where(v => !before.Contains(v.Id)).ToListAsync();
        var version = Assert.Single(saved);
        Assert.Equal(VersionOrigin.Genetic, version.Origin);
        var runId = Assert.IsType<Guid>(version.RunId);

        var run = await client.GetFromJsonAsync<JsonElement>($"/api/runs/{runId}");
        Assert.Equal("Completed", run.GetProperty("status").GetString());
        Assert.Equal("Genetic", run.GetProperty("engine").GetString());
        Assert.Equal(7, run.GetProperty("seed").GetInt32());
        Assert.Equal(3, run.GetProperty("timeLimitSeconds").GetInt32());
        Assert.Equal(version.Id, run.GetProperty("resultVersionId").GetGuid());
        var wall = run.GetProperty("wallSeconds").GetDouble();
        Assert.InRange(wall, 0.1, 30);

        var list = await client.GetFromJsonAsync<JsonElement>($"/api/runs?termId={termId}");
        Assert.Contains(list.EnumerateArray(), r => r.GetProperty("id").GetGuid() == runId);   // Runs page (FR-060)

        var acceptance = await client.GetFromJsonAsync<JsonElement>($"/api/versions/{version.Id}/acceptance");
        Assert.Equal(wall, acceptance.GetProperty("a6RunSeconds").GetDouble(), 3);              // A6 (§19.1, NFR-002)
        Assert.True(acceptance.GetProperty("a6Pass").GetBoolean());
    }
}
