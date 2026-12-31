using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Timetabling.Api.Tests.Import;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Import;

namespace Timetabling.Api.Tests;

/// <summary>
/// Background optimisation runs through the API (FR-060, NFR-002): start and poll to completion, cancel with the
/// best-so-far kept, one run at a time, validation errors as ProblemDetails, and A1–A6 per version (FR-039, RPT-011).
/// </summary>
[Collection(DatabaseCollection.Name)]
public class RunsEndpointsTests(TestDatabase database)
{
    private async Task<(WebApplicationFactory<Program> Factory, HttpClient Client, int TermId)> StartAsync()
    {
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!;
        await new SourceDataImporter(database.CreateContext).ImportAsync(dir);
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        var factory = new TestApiFactory();
        var client = factory.CreateClient();
        var terms = await client.GetFromJsonAsync<JsonElement>("/api/terms");
        var termId = terms.EnumerateArray().Single(t => t.GetProperty("name").GetString() == "Fall 2026/27").GetProperty("id").GetInt32();
        return (factory, client, termId);
    }

    private static async Task<JsonElement> PostRunAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/runs", body);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        Assert.NotNull(response.Headers.Location);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Task<JsonElement> GetRunAsync(HttpClient client, Guid id) => client.GetFromJsonAsync<JsonElement>($"/api/runs/{id}");

    private static string Status(JsonElement run) => run.GetProperty("status").GetString()!;

    private static bool IsFinished(JsonElement run) => Status(run) is "Completed" or "Failed" or "Cancelled";

    private static async Task<JsonElement> WaitAsync(HttpClient client, Guid id, Func<JsonElement, bool> until, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var run = await GetRunAsync(client, id);
            if (until(run)) return run;
            if (clock.Elapsed > timeout) Assert.Fail($"Run {id} did not reach the expected state in {timeout}: {run}");
            await Task.Delay(250);
        }
    }

    [DbFact]
    public async Task Run_completes_saves_a_version_and_reports_A6()
    {
        var (factory, client, termId) = await StartAsync();
        using var app = factory;
        // GA: CP-SAT needs more than 10 s on the full Fall instance (model building alone takes several seconds).
        var started = await PostRunAsync(client, new { termId, engine = "Genetic", timeLimitSeconds = 10, workers = 4, seed = 1 });
        Assert.Equal("Queued", Status(started));
        var id = started.GetProperty("id").GetGuid();

        var run = await WaitAsync(client, id, IsFinished, TimeSpan.FromSeconds(60));
        Assert.True(Status(run) == "Completed", run.ToString());
        var wall = run.GetProperty("wallSeconds").GetDouble();
        Assert.InRange(wall, 0.1, 10.5);                                       // NFR-002: the limit covers model building
        Assert.True(run.GetProperty("startedAt").GetDateTimeOffset() <= run.GetProperty("finishedAt").GetDateTimeOffset());
        var versionId = run.GetProperty("resultVersionId").GetGuid();

        var version = await client.GetFromJsonAsync<JsonElement>($"/api/versions/{versionId}");
        Assert.Equal("Genetic", version.GetProperty("origin").GetString());
        Assert.Equal(id, version.GetProperty("runId").GetGuid());
        Assert.Equal(wall, version.GetProperty("runSeconds").GetDouble(), 3);
        Assert.Equal(149, version.GetProperty("assignments").GetInt32());

        var acceptance = await client.GetFromJsonAsync<JsonElement>($"/api/versions/{versionId}/acceptance");
        Assert.Equal(wall, acceptance.GetProperty("a6RunSeconds").GetDouble(), 3);   // A6
        Assert.True(acceptance.GetProperty("a6Pass").GetBoolean());

        var list = await client.GetFromJsonAsync<JsonElement>($"/api/runs?termId={termId}");
        Assert.Contains(list.EnumerateArray(), r => r.GetProperty("id").GetGuid() == id);
        Assert.Equal(0, (await client.GetFromJsonAsync<JsonElement>("/api/runs?termId=99999")).GetArrayLength());
    }

    [DbFact]
    public async Task A_run_keeps_the_weights_and_data_it_was_solved_with()   // FR-046, NFR-010
    {
        var (factory, client, termId) = await StartAsync();
        using var app = factory;
        await using var db = database.CreateContext();
        var template = new ConstraintTemplate { Name = $"Inputs {Guid.NewGuid():N}" };
        template.Rules.AddRange((await db.ConstraintTemplates.AsNoTracking().Include(t => t.Rules).SingleAsync(t => t.IsDefault)).Rules
            .Select(r => new RuleSetting { RuleId = r.RuleId, Enabled = r.Enabled, Weight = r.RuleId == "SC-002" ? 321 : r.Weight }));
        db.ConstraintTemplates.Add(template);
        await db.SaveChangesAsync();

        async Task<JsonElement> InputsOfRunAsync()
        {
            var run = await PostRunAsync(client, new { termId, templateId = template.Id, engine = "Genetic", timeLimitSeconds = 2, workers = 2 });
            var id = run.GetProperty("id").GetGuid();
            await WaitAsync(client, id, IsFinished, TimeSpan.FromSeconds(60));
            return await client.GetFromJsonAsync<JsonElement>($"/api/runs/{id}/inputs");
        }
        static int? Weight(JsonElement inputs) => inputs.GetProperty("rules").EnumerateArray()
            .Single(r => r.GetProperty("ruleId").GetString() == "SC-002").GetProperty("weight").GetInt32();

        var first = await InputsOfRunAsync();
        Assert.Equal(321, Weight(first));
        Assert.Equal(template.Rules.Count, first.GetProperty("rules").GetArrayLength());

        // The template is edited: the old run keeps its weight, the new one has the new weight and the same data.
        await db.Set<RuleSetting>().Where(r => r.TemplateId == template.Id && r.RuleId == "SC-002").ExecuteUpdateAsync(s => s.SetProperty(r => r.Weight, 5));
        var second = await InputsOfRunAsync();
        Assert.Equal(5, Weight(second));
        Assert.Equal(321, Weight(await client.GetFromJsonAsync<JsonElement>($"/api/runs/{first.GetProperty("runId").GetGuid()}/inputs")));
        Assert.Equal(16, first.GetProperty("dataFingerprint").GetString()!.Length);
        Assert.Equal(first.GetProperty("dataFingerprint").GetString(), second.GetProperty("dataFingerprint").GetString());

        // Changed data gives another fingerprint.
        var hall = await db.Halls.Where(h => h.IsActive).OrderBy(h => h.Id).FirstAsync();
        hall.Capacity++;
        await db.SaveChangesAsync();
        var third = await InputsOfRunAsync();
        hall.Capacity--;
        await db.SaveChangesAsync();
        Assert.NotEqual(first.GetProperty("dataFingerprint").GetString(), third.GetProperty("dataFingerprint").GetString());

        // A run from before this was recorded says so with nulls; an unknown run is 404.
        var old = first.GetProperty("runId").GetGuid();
        await db.Database.ExecuteSqlAsync($"UPDATE runs SET rules = NULL, data_fingerprint = NULL WHERE id = {old}");
        var inputs = await client.GetFromJsonAsync<JsonElement>($"/api/runs/{old}/inputs");
        Assert.Equal(JsonValueKind.Null, inputs.GetProperty("rules").ValueKind);
        Assert.Equal(JsonValueKind.Null, inputs.GetProperty("dataFingerprint").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/runs/{Guid.NewGuid()}/inputs")).StatusCode);
    }

    [DbFact]
    public async Task Cancel_stops_a_running_run_and_keeps_the_best_so_far()
    {
        var (factory, client, termId) = await StartAsync();
        using var app = factory;
        var id = (await PostRunAsync(client, new { termId, engine = "Genetic", timeLimitSeconds = 120, workers = 4, seed = 1 })).GetProperty("id").GetGuid();
        // Wait for the first progress save, so the GA has a best individual.
        await WaitAsync(client, id, r => Status(r) == "Running" && r.GetProperty("elapsedSeconds").ValueKind == JsonValueKind.Number,
            TimeSpan.FromSeconds(60));

        var cancel = await client.PostAsync($"/api/runs/{id}/cancel", null);
        Assert.Equal(HttpStatusCode.Accepted, cancel.StatusCode);
        var clock = Stopwatch.StartNew();
        var run = await WaitAsync(client, id, IsFinished, TimeSpan.FromSeconds(60));
        Assert.Equal("Cancelled", Status(run));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60));
        Assert.True(run.GetProperty("wallSeconds").GetDouble() < 120);
        var versionId = run.GetProperty("resultVersionId").GetGuid();                     // best-so-far kept
        var version = await client.GetFromJsonAsync<JsonElement>($"/api/versions/{versionId}");
        Assert.Equal("Genetic", version.GetProperty("origin").GetString());

        // A finished run cannot be cancelled again: 409 as ProblemDetails.
        var again = await client.PostAsync($"/api/runs/{id}/cancel", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("application/problem+json", again.Content.Headers.ContentType?.MediaType);
    }

    [DbFact]
    public async Task Cancel_reaches_CP_SAT_even_during_model_building()
    {
        var (factory, client, termId) = await StartAsync();
        using var app = factory;
        var id = (await PostRunAsync(client, new { termId, engine = "CpSat", timeLimitSeconds = 120, workers = 4 })).GetProperty("id").GetGuid();
        await WaitAsync(client, id, r => Status(r) == "Running", TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync($"/api/runs/{id}/cancel", null)).StatusCode);
        var run = await WaitAsync(client, id, IsFinished, TimeSpan.FromSeconds(60));
        Assert.Equal("Cancelled", Status(run));
        Assert.True(run.GetProperty("elapsedSeconds").GetDouble() < 60, run.ToString());
    }

    [DbFact]
    public async Task Runs_execute_one_at_a_time_and_a_queued_run_can_be_cancelled()
    {
        var (factory, client, termId) = await StartAsync();
        using var app = factory;
        var first = (await PostRunAsync(client, new { termId, engine = "Genetic", timeLimitSeconds = 5, workers = 2 })).GetProperty("id").GetGuid();
        var second = (await PostRunAsync(client, new { termId, engine = "Genetic", timeLimitSeconds = 5, workers = 2 })).GetProperty("id").GetGuid();
        var third = (await PostRunAsync(client, new { termId, engine = "CpSat", timeLimitSeconds = 5 })).GetProperty("id").GetGuid();

        // The third is still waiting behind the first two: cancelling it never starts it.
        var cancel = await client.PostAsync($"/api/runs/{third}/cancel", null);
        Assert.Equal(HttpStatusCode.Accepted, cancel.StatusCode);
        Assert.Equal("Cancelled", Status(await cancel.Content.ReadFromJsonAsync<JsonElement>()));

        var clock = Stopwatch.StartNew();
        while (true)
        {
            var a = await GetRunAsync(client, first);
            var b = await GetRunAsync(client, second);
            Assert.False(Status(a) == "Running" && Status(b) == "Running", "Two runs were running at the same time.");
            if (IsFinished(a) && IsFinished(b)) break;
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(90), "Runs did not finish.");
            await Task.Delay(200);
        }
        var r1 = await GetRunAsync(client, first);
        var r2 = await GetRunAsync(client, second);
        Assert.Equal("Completed", Status(r1));
        Assert.Equal("Completed", Status(r2));
        Assert.True(r2.GetProperty("startedAt").GetDateTimeOffset() >= r1.GetProperty("finishedAt").GetDateTimeOffset());
        var r3 = await GetRunAsync(client, third);
        Assert.Equal("Cancelled", Status(r3));
        Assert.Equal(JsonValueKind.Null, r3.GetProperty("startedAt").ValueKind);
    }

    [DbFact]
    public async Task Invalid_requests_return_ProblemDetails()
    {
        var (factory, client, termId) = await StartAsync();
        using var app = factory;

        async Task<JsonElement> BadAsync(object body)
        {
            var response = await client.PostAsJsonAsync("/api/runs", body);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        }

        Assert.True((await BadAsync(new { termId, engine = "CpSat", timeLimitSeconds = 601 })).TryGetProperty("TimeLimitSeconds", out _));   // NFR-002
        Assert.True((await BadAsync(new { termId, engine = "CpSat", timeLimitSeconds = 0 })).TryGetProperty("TimeLimitSeconds", out _));
        Assert.True((await BadAsync(new { engine = "CpSat" })).TryGetProperty("TermId", out _));
        Assert.True((await BadAsync(new { termId })).TryGetProperty("Engine", out _));
        Assert.True((await BadAsync(new { termId = 99999, engine = "CpSat" })).TryGetProperty("TermId", out _));
        Assert.True((await BadAsync(new { termId, engine = "CpSat", templateId = 99999 })).TryGetProperty("TemplateId", out _));
        var badEngine = await client.PostAsJsonAsync("/api/runs", new { termId, engine = "Annealing" });
        Assert.Equal(HttpStatusCode.BadRequest, badEngine.StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/runs/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/runs/{Guid.NewGuid()}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/versions/{Guid.NewGuid()}/acceptance")).StatusCode);
    }

    [DbFact]
    public async Task Acceptance_of_the_manual_draft_matches_the_evaluator()
    {
        var (factory, client, termId) = await StartAsync();
        using var app = factory;
        var versions = await client.GetFromJsonAsync<JsonElement>($"/api/versions?termId={termId}");
        var manual = versions.EnumerateArray().Single(v => v.GetProperty("origin").GetString() == "Import");
        Assert.Equal(JsonValueKind.Null, manual.GetProperty("runSeconds").ValueKind);
        Assert.Equal(JsonValueKind.Null, manual.GetProperty("firstFeasibleSeconds").ValueKind);   // RPT-009: no run
        var id = manual.GetProperty("id").GetGuid();

        var a = await client.GetFromJsonAsync<JsonElement>($"/api/versions/{id}/acceptance");
        var evaluation = await client.GetFromJsonAsync<JsonElement>($"/api/versions/{id}/evaluation");
        // §19.1 baseline (see ManualDraftBaselineTests): A2 4, A3 108/116, A4 7, A5 31; A1 = the evaluator's hard count.
        Assert.Equal(evaluation.GetProperty("hardViolationCount").GetInt32(), a.GetProperty("a1HardViolations").GetInt32());
        Assert.Equal(4, a.GetProperty("a1HardByRule").GetProperty("HC-010").GetInt32());
        Assert.False(a.GetProperty("a1Pass").GetBoolean());
        Assert.Equal(4, a.GetProperty("a2DoubleBookings").GetInt32());
        Assert.Equal(116, a.GetProperty("a3SectionsWithPreference").GetInt32());
        Assert.Equal(108, a.GetProperty("a3SectionsInPreferredSlot").GetInt32());
        Assert.True(a.GetProperty("a3Pass").GetBoolean());
        Assert.Equal(7, a.GetProperty("a4SaturdayBreaches").GetInt32());
        Assert.False(a.GetProperty("a4Pass").GetBoolean());
        Assert.Equal(31, a.GetProperty("a5Unassigned").GetInt32());
        Assert.False(a.GetProperty("a5Pass").GetBoolean());
        Assert.Equal(JsonValueKind.Null, a.GetProperty("a6RunSeconds").ValueKind);
        Assert.Equal(evaluation.GetProperty("softPenalty").GetInt64(), a.GetProperty("softPenalty").GetInt64());
    }
}
