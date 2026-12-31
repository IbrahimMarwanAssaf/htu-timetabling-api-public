using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Timetabling.Api.Tests.Management;

/// <summary>FE-07: offering and sections (FR-050, D-11, D-20, HC-011). FE-08: templates (FR-017, FR-054, D-26, D-28, D-47).</summary>
public partial class ManagementEndpointsTests
{
    [DbFact]
    public async Task Offering_adds_and_removes_courses_and_sections()
    {
        var offered = await Client.GetFromJsonAsync<JsonElement>($"/api/offerings/{TermId}");
        var offeredIds = offered.EnumerateArray().Select(o => o.GetProperty("courseGroupId").GetInt32()).ToHashSet();
        var groups = await Client.GetFromJsonAsync<JsonElement>("/api/course-groups");
        var newGroup = groups.EnumerateArray().Select(g => g.GetProperty("id").GetInt32()).First(g => !offeredIds.Contains(g));
        var url = $"/api/offerings/{TermId}/{newGroup}";

        var added = await OkAsync(await Client.PostAsJsonAsync($"/api/offerings/{TermId}", new { courseGroupId = newGroup, sectionCount = 2 }),
            HttpStatusCode.Created);
        Assert.Equal([1, 2], added.GetProperty("sections").EnumerateArray().Select(s => s.GetProperty("number").GetInt32()).ToArray());
        await AssertProblemAsync(await Client.PostAsJsonAsync($"/api/offerings/{TermId}", new { courseGroupId = newGroup, sectionCount = 1 }),
            HttpStatusCode.Conflict);
        await AssertProblemAsync(await Client.PostAsJsonAsync($"/api/offerings/{TermId}", new { courseGroupId = 999999, sectionCount = 1 }),
            HttpStatusCode.BadRequest);

        // More sections get the next numbers; fewer removes the highest-numbered ones.
        var four = await OkAsync(await Client.PutAsJsonAsync($"{url}/section-count", new { count = 4 }));
        Assert.Equal([1, 2, 3, 4], four.GetProperty("sections").EnumerateArray().Select(s => s.GetProperty("number").GetInt32()).ToArray());
        var one = await OkAsync(await Client.PutAsJsonAsync($"{url}/section-count", new { count = 1 }));
        Assert.Equal([1], one.GetProperty("sections").EnumerateArray().Select(s => s.GetProperty("number").GetInt32()).ToArray());
        await AssertProblemAsync(await Client.PutAsJsonAsync($"{url}/section-count", new { count = 0 }), HttpStatusCode.BadRequest);

        await OkAsync(await Client.DeleteAsync(url), HttpStatusCode.NoContent);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync(url)).StatusCode);

        // Sections of the imported draft are used by a version: never deleted (409 naming the version).
        var foc = offered.EnumerateArray().Single(o => o.GetProperty("label").GetString() == "FoC");
        var focUrl = $"/api/offerings/{TermId}/{foc.GetProperty("courseGroupId").GetInt32()}";
        var count = foc.GetProperty("sections").GetArrayLength();
        var refused = await Client.PutAsJsonAsync($"{focUrl}/section-count", new { count = count - 1 });
        await AssertProblemAsync(refused, HttpStatusCode.Conflict);
        Assert.Contains("(Import)", await refused.Content.ReadAsStringAsync());
        await AssertProblemAsync(await Client.DeleteAsync(focUrl), HttpStatusCode.Conflict);
        Assert.Equal(count, (await Client.GetFromJsonAsync<JsonElement>(focUrl)).GetProperty("sections").GetArrayLength());
    }

    [DbFact]
    public async Task Section_size_and_extra_seats_follow_HC011()
    {
        var offered = await Client.GetFromJsonAsync<JsonElement>($"/api/offerings/{TermId}");
        var groups = (await Client.GetFromJsonAsync<JsonElement>("/api/course-groups")).EnumerateArray()
            .ToDictionary(g => g.GetProperty("id").GetInt32(), g => g.GetProperty("sectionLimit").GetInt32());
        var offering = offered.EnumerateArray().First(o => groups[o.GetProperty("courseGroupId").GetInt32()] == 24);   // non-Pearson (D-20)
        var section = offering.GetProperty("sections")[0].GetProperty("id").GetInt32();
        var url = $"/api/sections/{section}";

        // D-20: +1 or +2 only.
        await AssertRuleAsync(await Client.PutAsJsonAsync(url, new { planningSize = (int?)null, capacityOverride = 3 }), "HC-011", "CapacityOverride");
        // 25 students need one approved extra seat over 24.
        await AssertRuleAsync(await Client.PutAsJsonAsync(url, new { planningSize = 25, capacityOverride = 0 }), "HC-011", "PlanningSize");
        var ok = await OkAsync(await Client.PutAsJsonAsync(url, new { planningSize = 25, capacityOverride = 1 }));
        Assert.Equal(25, ok.GetProperty("planningSize").GetInt32());
        Assert.Equal(1, ok.GetProperty("capacityOverride").GetInt32());
        Assert.Equal(24, ok.GetProperty("sectionLimit").GetInt32());
        await AssertProblemAsync(await Client.PutAsJsonAsync(url, new { planningSize = 0, capacityOverride = 0 }), HttpStatusCode.BadRequest);

        var restored = await OkAsync(await Client.PutAsJsonAsync(url, new { planningSize = (int?)null, capacityOverride = 0 }));
        Assert.Equal(JsonValueKind.Null, restored.GetProperty("planningSize").ValueKind);
    }

    [DbFact]
    public async Task Templates_are_copied_edited_and_the_default_is_protected()
    {
        var templates = await Client.GetFromJsonAsync<JsonElement>("/api/templates");
        var defaultId = templates.EnumerateArray().Single(t => t.GetProperty("isDefault").GetBoolean()).GetProperty("id").GetInt32();

        var copy = await OkAsync(await Client.PostAsJsonAsync($"/api/templates/{defaultId}/copy", new { name = "Sample template" }), HttpStatusCode.Created);
        var id = copy.GetProperty("id").GetInt32();
        Assert.False(copy.GetProperty("isDefault").GetBoolean());
        Assert.Equal(templates.EnumerateArray().Single(t => t.GetProperty("id").GetInt32() == defaultId).GetProperty("rules").GetArrayLength(),
            copy.GetProperty("rules").GetArrayLength());
        await AssertProblemAsync(await Client.PostAsJsonAsync($"/api/templates/{defaultId}/copy", new { name = "sample TEMPLATE" }), HttpStatusCode.Conflict);

        var renamed = await OkAsync(await Client.PutAsJsonAsync($"/api/templates/{id}/name", new { name = "Sample template 2" }));
        Assert.Equal("Sample template 2", renamed.GetProperty("name").GetString());

        // D-26: soft weights and enabled flags are editable.
        var edited = await OkAsync(await Client.PutAsJsonAsync($"/api/templates/{id}/rules",
            new { rules = new object[] { new { ruleId = "SC-002", enabled = true, weight = 250 }, new { ruleId = "SC-009", enabled = false } } }));
        var rules = edited.GetProperty("rules").EnumerateArray().ToDictionary(r => r.GetProperty("ruleId").GetString()!);
        Assert.Equal(250, rules["SC-002"].GetProperty("weight").GetInt32());
        Assert.False(rules["SC-009"].GetProperty("enabled").GetBoolean());
        Assert.Equal(10, rules["SC-009"].GetProperty("weight").GetInt32());              // weight kept (D-26 default)
        Assert.True(rules["HC-001"].GetProperty("isHard").GetBoolean());

        // §10: hard rules cannot be disabled; D-47: SC-021 stays off; unknown rule and negative weight are malformed.
        await AssertRuleAsync(await Client.PutAsJsonAsync($"/api/templates/{id}/rules",
            new { rules = new[] { new { ruleId = "HC-001", enabled = false } } }), "HC-001", "Rules[0].Enabled");
        await AssertRuleAsync(await Client.PutAsJsonAsync($"/api/templates/{id}/rules",
            new { rules = new[] { new { ruleId = "SC-021", enabled = true } } }), "SC-021", "Rules[0].Enabled");
        await AssertProblemAsync(await Client.PutAsJsonAsync($"/api/templates/{id}/rules",
            new { rules = new[] { new { ruleId = "SC-999", enabled = true } } }), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await Client.PutAsJsonAsync($"/api/templates/{id}/rules",
            new { rules = new object[] { new { ruleId = "SC-002", enabled = true, weight = -1 } } }), HttpStatusCode.BadRequest);

        // Set as default; the default can't be deleted.
        Assert.True((await OkAsync(await Client.PostAsync($"/api/templates/{id}/default", null))).GetProperty("isDefault").GetBoolean());
        var after = await Client.GetFromJsonAsync<JsonElement>("/api/templates");
        Assert.Equal(id, after.EnumerateArray().Single(t => t.GetProperty("isDefault").GetBoolean()).GetProperty("id").GetInt32());
        await AssertProblemAsync(await Client.DeleteAsync($"/api/templates/{id}"), HttpStatusCode.Conflict);

        await OkAsync(await Client.PostAsync($"/api/templates/{defaultId}/default", null));
        await OkAsync(await Client.DeleteAsync($"/api/templates/{id}"), HttpStatusCode.NoContent);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"/api/templates/{id}")).StatusCode);
    }
}
