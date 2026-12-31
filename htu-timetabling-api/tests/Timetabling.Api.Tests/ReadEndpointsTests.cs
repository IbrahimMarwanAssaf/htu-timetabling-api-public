using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Timetabling.Api.Tests.Import;
using Timetabling.Infrastructure.Import;

namespace Timetabling.Api.Tests;

/// <summary>Read endpoints over the imported benchmark data (FR-012, FR-050, FR-051, FR-052, FR-044).</summary>
[Collection(DatabaseCollection.Name)]
public class ReadEndpointsTests(TestDatabase database)
{
    private async Task<HttpClient> ClientAsync()
    {
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!;
        await new SourceDataImporter(database.CreateContext).ImportAsync(dir);
        // Environment variables override user-secrets, so the API uses the test database.
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        return new TestApiFactory().CreateClient();
    }

    [DbFact]
    public async Task Serves_the_imported_term()
    {
        using var client = await ClientAsync();
        var terms = await client.GetFromJsonAsync<JsonElement>("/api/terms");
        var fall = terms.EnumerateArray().Single(t => t.GetProperty("name").GetString() == "Fall 2026/27");
        Assert.Equal("Fall", fall.GetProperty("kind").GetString());   // enums as names
        var termId = fall.GetProperty("id").GetInt32();

        var offerings = await client.GetFromJsonAsync<JsonElement>($"/api/offerings/{termId}");
        Assert.Equal(43, offerings.GetArrayLength());
        Assert.Equal(149, offerings.EnumerateArray().Sum(o => o.GetProperty("sections").GetArrayLength()));

        var instructors = await client.GetFromJsonAsync<JsonElement>($"/api/instructors?termId={termId}");
        Assert.Equal(37, instructors.GetArrayLength());
        Assert.Equal(36, instructors.EnumerateArray().Count(i => i.GetProperty("preference").ValueKind == JsonValueKind.Object));

        Assert.Equal(12, (await client.GetFromJsonAsync<JsonElement>($"/api/clash-groups?termId={termId}")).GetArrayLength());

        var versions = await client.GetFromJsonAsync<JsonElement>($"/api/versions?termId={termId}");
        // Solver versions from the runs tests may share the test database; the imported one is unique.
        var version = Assert.Single(versions.EnumerateArray(), v => v.GetProperty("origin").GetString() == "Import");
        var assignments = await client.GetFromJsonAsync<JsonElement>($"/api/versions/{version.GetProperty("id").GetGuid()}/assignments");
        Assert.Equal(149, assignments.GetArrayLength());
        Assert.Equal(2, assignments.EnumerateArray().Count(a => a.GetProperty("length").GetInt32() == 2));   // D-39 blocks

        var evaluation = await client.GetFromJsonAsync<JsonElement>($"/api/versions/{version.GetProperty("id").GetGuid()}/evaluation");
        Assert.False(evaluation.GetProperty("isFeasible").GetBoolean());
        Assert.Equal(31, evaluation.GetProperty("unassignedSectionIds").GetArrayLength());
        Assert.Contains(evaluation.GetProperty("hardViolations").EnumerateArray(), v => v.GetProperty("ruleId").GetString() == "HC-022");

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/offerings/99999")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/openapi/v1.json")).StatusCode);
    }
}
