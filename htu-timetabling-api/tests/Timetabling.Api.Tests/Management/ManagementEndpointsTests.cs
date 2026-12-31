using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Timetabling.Api.Tests.Import;
using Timetabling.Infrastructure.Import;

namespace Timetabling.Api.Tests.Management;

/// <summary>
/// Imports SourceData into a freshly created test database once for the management tests, and drops it again
/// afterwards: these tests change instructors, halls, offerings and templates, and the other test classes of the
/// collection count the imported data.
/// </summary>
public sealed class ManagementFixture : IAsyncLifetime
{
    private readonly TestDatabase database = new();
    public WebApplicationFactory<Program>? Factory { get; private set; }
    public HttpClient Client => Factory!.CreateClient();
    public int FallTermId { get; private set; }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(TestDatabase.ConnectionString)) return;
        await database.ResetAsync();
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!;
        await new SourceDataImporter(database.CreateContext).ImportAsync(dir);
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        Factory = new TestApiFactory();
        var terms = await Client.GetFromJsonAsync<JsonElement>("/api/terms");
        FallTermId = terms.EnumerateArray().Single(t => t.GetProperty("name").GetString() == "Fall 2026/27").GetProperty("id").GetInt32();
    }

    public async Task DisposeAsync()
    {
        if (Factory is not null) await Factory.DisposeAsync();
        await database.ResetAsync();
    }
}

/// <summary>
/// Management write endpoints for FE-05…FE-08 (FR-051, FR-052, FR-053, FR-050, FR-054, FR-055, FR-017, D-11, D-18…D-23,
/// D-26, D-28, HC-011): one success and the main error per rule. Each test leaves the data it changes as it found it,
/// or changes data no other test reads.
/// </summary>
[Collection(DatabaseCollection.Name)]
public partial class ManagementEndpointsTests(ManagementFixture fixture) : IClassFixture<ManagementFixture>
{
    private HttpClient Client => fixture.Client;
    private int TermId => fixture.FallTermId;

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {body}");
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>A 422 ProblemDetails naming <paramref name="ruleId"/> and the field.</summary>
    private static async Task AssertRuleAsync(HttpResponseMessage response, string ruleId, string field)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"Expected 422 {ruleId}, got {response.StatusCode}: {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = JsonDocument.Parse(body).RootElement;
        Assert.Equal(ruleId, problem.GetProperty("ruleId").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), $"No error for {field}: {body}");
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    private async Task<JsonElement> CourseGroupAsync(string label) =>
        (await Client.GetFromJsonAsync<JsonElement>("/api/course-groups")).EnumerateArray().Single(g => g.GetProperty("label").GetString() == label);

    private async Task<JsonElement> HallAsync(string code) =>
        (await Client.GetFromJsonAsync<JsonElement>("/api/halls")).EnumerateArray().Single(h => h.GetProperty("code").GetString() == code);
}
