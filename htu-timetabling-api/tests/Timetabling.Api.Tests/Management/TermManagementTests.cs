using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Timetabling.Api.Tests.Management;

/// <summary>
/// FE-07: creating a term (D-01, D-38) and pre-filling its offering from last year (FR-050, D-11, D-52). Terms can't
/// be deleted, so each test uses its own terms.
/// </summary>
public partial class ManagementEndpointsTests
{
    private Task<HttpResponseMessage> PostTermAsync(string kind, int year) =>
        Client.PostAsJsonAsync("/api/terms", new { kind, academicYearStart = year });

    private async Task<int> CreateTermAsync(string kind, int year) =>
        (await OkAsync(await PostTermAsync(kind, year), HttpStatusCode.Created)).GetProperty("id").GetInt32();

    private Task<HttpResponseMessage> PrefillAsync(int termId) => Client.PostAsync($"/api/terms/{termId}/prefill-offering", null);

    /// <summary>Course group ID → number of sections.</summary>
    private async Task<Dictionary<int, int>> SectionCountsAsync(int termId) =>
        (await Client.GetFromJsonAsync<JsonElement>($"/api/offerings/{termId}")).EnumerateArray()
            .ToDictionary(o => o.GetProperty("courseGroupId").GetInt32(), o => o.GetProperty("sections").GetArrayLength());

    private static async Task AssertConflictAsync(HttpResponseMessage response, string expectedText)
    {
        await AssertProblemAsync(response, HttpStatusCode.Conflict);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(expectedText, problem.GetProperty("detail").GetString());
    }

    [DbFact]
    public async Task New_term_is_prefilled_from_the_same_term_of_last_year_once()
    {
        var created = await PostTermAsync("Fall", 2027);
        var term = await OkAsync(created, HttpStatusCode.Created);
        Assert.Equal("Fall 2027/28", term.GetProperty("name").GetString());              // D-38
        var id = term.GetProperty("id").GetInt32();
        Assert.Equal(id, (await Client.GetFromJsonAsync<JsonElement>(created.Headers.Location)).GetProperty("id").GetInt32());
        Assert.Empty(await SectionCountsAsync(id));

        // A planning size and an extra seat in the source belong to that term (D-11, D-20): not copied.
        var source = await Client.GetFromJsonAsync<JsonElement>($"/api/offerings/{TermId}");
        var sectionUrl = $"/api/sections/{source[0].GetProperty("sections")[0].GetProperty("id").GetInt32()}";
        await OkAsync(await Client.PutAsJsonAsync(sectionUrl, new { planningSize = 20, capacityOverride = 1 }));
        var result = await OkAsync(await PrefillAsync(id));
        await OkAsync(await Client.PutAsJsonAsync(sectionUrl, new { planningSize = (int?)null, capacityOverride = 0 }));

        // The answer names the source term and what was copied.
        Assert.Equal(id, result.GetProperty("term").GetProperty("id").GetInt32());
        Assert.Equal("Fall 2026/27", result.GetProperty("sourceTerm").GetProperty("name").GetString());
        var expected = await SectionCountsAsync(TermId);
        Assert.Equal(expected.Count, result.GetProperty("courseGroupCount").GetInt32());
        Assert.Equal(expected.Values.Sum(), result.GetProperty("sectionCount").GetInt32());
        Assert.Equal(expected, result.GetProperty("courses").EnumerateArray()
            .ToDictionary(c => c.GetProperty("courseGroupId").GetInt32(), c => c.GetProperty("sectionCount").GetInt32()));

        // The same courses and counts are stored, with plain sections 1…n.
        Assert.Equal(expected, await SectionCountsAsync(id));
        var offered = (await Client.GetFromJsonAsync<JsonElement>($"/api/offerings/{id}")).EnumerateArray().ToList();
        Assert.All(offered, o =>
        {
            var sections = o.GetProperty("sections").EnumerateArray().ToList();
            Assert.Equal(Enumerable.Range(1, sections.Count), sections.Select(s => s.GetProperty("number").GetInt32()));
            Assert.All(sections, s =>
            {
                Assert.Equal(JsonValueKind.Null, s.GetProperty("planningSize").ValueKind);
                Assert.Equal(0, s.GetProperty("capacityOverride").GetInt32());
                Assert.Equal(JsonValueKind.Null, s.GetProperty("sourceFile").ValueKind);
            });
        });

        // D-55, D-61: the 36 answers of the Fall 2026/27 form are carried over once, at creation; NewTermStartTests has the details.
        Assert.Equal(0, result.GetProperty("start").GetProperty("instructorsWithCarriedAnswers").GetInt32());
        Assert.Equal(36, term.GetProperty("start").GetProperty("instructorsWithCarriedAnswers").GetInt32());
        var answers = (await Client.GetFromJsonAsync<JsonElement>($"/api/instructors/form-answers?termId={id}")).EnumerateArray().ToList();
        Assert.Equal(36, answers.Count(a => a.GetProperty("status").GetString() == "CarriedOver" && a.GetProperty("carriedFromTerm").GetString() == "Fall 2026/27"));

        // D-52: a second pre-fill is refused and keeps the administrator's edit.
        var edited = offered[0].GetProperty("courseGroupId").GetInt32();
        await OkAsync(await Client.PutAsJsonAsync($"/api/offerings/{id}/{edited}/section-count", new { count = expected[edited] + 1 }));
        await AssertConflictAsync(await PrefillAsync(id), "Fall 2027/28 already has an offering");
        Assert.Equal(expected[edited] + 1, (await SectionCountsAsync(id))[edited]);
    }

    [DbFact]
    public async Task Summer_is_prefilled_from_last_summer()
    {
        var id = await CreateTermAsync("Summer", 2026);
        var result = await OkAsync(await PrefillAsync(id));
        var source = result.GetProperty("sourceTerm");
        Assert.Equal("Summer 2025/26", source.GetProperty("name").GetString());
        Assert.Equal(await SectionCountsAsync(source.GetProperty("id").GetInt32()), await SectionCountsAsync(id));
    }

    [DbFact]
    public async Task Term_must_be_new_and_valid()
    {
        await AssertConflictAsync(await PostTermAsync("Fall", 2026), "Fall 2026/27 already exists");   // the imported term
        await AssertProblemAsync(await PostTermAsync("Winter", 2027), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await Client.PostAsJsonAsync("/api/terms", new { kind = 7, academicYearStart = 2027 }), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await PostTermAsync("Fall", 27), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await Client.PostAsJsonAsync("/api/terms", new { }), HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync("/api/terms/999999")).StatusCode);
    }

    [DbFact]
    public async Task Prefill_says_when_there_is_nothing_to_copy()
    {
        // No Spring term at all: a Fall of the same year is never used instead.
        var empty = await CreateTermAsync("Spring", 2030);
        await AssertConflictAsync(await PrefillAsync(empty), "There is no Spring 2029/30 term");

        // The earlier term exists but has no offering.
        var next = await CreateTermAsync("Spring", 2031);
        await AssertConflictAsync(await PrefillAsync(next), "Spring 2030/31 has no offering");
        Assert.Empty(await SectionCountsAsync(next));

        Assert.Equal(HttpStatusCode.NotFound, (await PrefillAsync(999999)).StatusCode);
    }

    [DbFact]
    public async Task Dean_can_read_terms_but_not_create_or_prefill()
    {
        var client = Client;
        client.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, "Dean");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/terms/{TermId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/terms", new { kind = "Fall", academicYearStart = 2040 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/terms/{TermId}/prefill-offering", null)).StatusCode);
    }
}
