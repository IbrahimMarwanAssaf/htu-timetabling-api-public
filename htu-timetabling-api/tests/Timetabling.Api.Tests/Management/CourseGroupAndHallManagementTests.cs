using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Timetabling.Api.Tests.Management;

/// <summary>FE-06: course groups (FR-052, FR-053, D-13, D-19, D-20, D-39, D-40) and halls (FR-012, §13.0, D-18).</summary>
public partial class ManagementEndpointsTests
{
    private static object CourseGroupBody(JsonElement g, Action<Dictionary<string, object?>>? change = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["title"] = g.GetProperty("title").GetString(),
            ["pearson"] = g.GetProperty("pearson").GetString(),
            ["needsComputers"] = g.GetProperty("needsComputers").GetBoolean(),
            ["isOnline"] = g.GetProperty("isOnline").GetBoolean(),
            ["meetingSlots"] = g.GetProperty("meetingSlots").GetInt32(),
            ["codes"] = g.GetProperty("codes").EnumerateArray().Select(c => c.GetString()).ToArray(),
            ["fixedHallIds"] = Array.Empty<int>(),
        };
        change?.Invoke(body);
        return body;
    }

    [DbFact]
    public async Task Course_group_is_edited_within_the_hall_and_meeting_rules()
    {
        var foc = await CourseGroupAsync("FoC");
        var id = foc.GetProperty("id").GetInt32();
        var original = await OkAsync(await Client.GetAsync($"/api/course-groups/{id}"));
        var focHalls = original.GetProperty("fixedHalls").EnumerateArray().Select(h => h.GetProperty("id").GetInt32()).ToArray();
        Assert.Equal(2, focHalls.Length);                                                 // HC-021: IJC-01, IJC-02
        var s207 = (await HallAsync("S-207")).GetProperty("id").GetInt32();              // no computers (§13.0)
        var url = $"/api/course-groups/{id}";

        // D-20: Pearson HNC sets the section limit to 22; codes are replaced (D-13).
        var edited = await OkAsync(await Client.PutAsJsonAsync(url, CourseGroupBody(foc, b =>
        {
            b["pearson"] = "HNC";
            b["codes"] = new[] { "Sample-1", "Sample-2" };
            b["fixedHallIds"] = focHalls;
        })));
        Assert.Equal(22, edited.GetProperty("sectionLimit").GetInt32());
        Assert.Equal(["Sample-1", "Sample-2"], edited.GetProperty("codes").EnumerateArray().Select(c => c.GetString()!).ToArray());
        Assert.Equal(2, edited.GetProperty("fixedHalls").GetArrayLength());

        // HC-013 / D-39: 1 or 2 slots only.
        await AssertRuleAsync(await Client.PutAsJsonAsync(url, CourseGroupBody(foc, b => b["meetingSlots"] = 3)), "HC-013", "MeetingSlots");
        // HC-028 / D-07: online courses use no hall.
        await AssertRuleAsync(await Client.PutAsJsonAsync(url, CourseGroupBody(foc, b => { b["isOnline"] = true; b["fixedHallIds"] = focHalls; })),
            "HC-028", "FixedHallIds");
        // HC-023 / D-19: a course that needs computers cannot be fixed to a hall without them.
        await AssertRuleAsync(await Client.PutAsJsonAsync(url, CourseGroupBody(foc, b => { b["needsComputers"] = true; b["fixedHallIds"] = new[] { s207 }; })),
            "HC-023", "FixedHallIds");
        // Malformed: no codes, unknown hall.
        await AssertProblemAsync(await Client.PutAsJsonAsync(url, CourseGroupBody(foc, b => b["codes"] = Array.Empty<string>())), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await Client.PutAsJsonAsync(url, CourseGroupBody(foc, b => b["fixedHallIds"] = new[] { 999999 })), HttpStatusCode.BadRequest);

        // Restore the imported state.
        var restored = await OkAsync(await Client.PutAsJsonAsync(url, CourseGroupBody(original, b => b["fixedHallIds"] = focHalls)));
        Assert.Equal(original.GetProperty("sectionLimit").GetInt32(), restored.GetProperty("sectionLimit").GetInt32());
        Assert.Equal(original.GetProperty("codes").GetRawText(), restored.GetProperty("codes").GetRawText());
    }

    [DbFact]
    public async Task Hall_is_edited_and_keeps_computers_for_fixed_courses()
    {
        var hall = await HallAsync("N-001");
        var id = hall.GetProperty("id").GetInt32();
        var edited = await OkAsync(await Client.PutAsJsonAsync($"/api/halls/{id}",
            new { capacity = 31, hasComputers = true, equipment = "  Sample equipment ", isActive = false }));
        Assert.Equal(31, edited.GetProperty("capacity").GetInt32());
        Assert.Equal("Sample equipment", edited.GetProperty("equipment").GetString());
        Assert.False(edited.GetProperty("isActive").GetBoolean());
        await AssertProblemAsync(await Client.PutAsJsonAsync($"/api/halls/{id}", new { capacity = 0, hasComputers = false, isActive = true }),
            HttpStatusCode.BadRequest);
        var restored = await OkAsync(await Client.PutAsJsonAsync($"/api/halls/{id}",
            new { capacity = hall.GetProperty("capacity").GetInt32(), hasComputers = false, equipment = (string?)null, isActive = true }));
        Assert.Equal(JsonValueKind.Null, restored.GetProperty("equipment").ValueKind);

        // HC-023 / D-19: IJC-01 is a fixed hall of FoC, which needs computers.
        var ijc = await HallAsync("IJC-01");
        await AssertRuleAsync(await Client.PutAsJsonAsync($"/api/halls/{ijc.GetProperty("id").GetInt32()}",
            new { capacity = 35, hasComputers = false, isActive = true }), "HC-023", "HasComputers");

        // Aliases: unique across halls, and never a hall code (D-18).
        var withAlias = await OkAsync(await Client.PostAsJsonAsync($"/api/halls/{id}/aliases", new { alias = "Sample N1" }));
        Assert.Contains("Sample N1", withAlias.GetProperty("aliases").EnumerateArray().Select(a => a.GetString()));
        await AssertProblemAsync(await Client.PostAsJsonAsync($"/api/halls/{id}/aliases", new { alias = "W-B07" }), HttpStatusCode.Conflict);
        await AssertProblemAsync(await Client.PostAsJsonAsync($"/api/halls/{id}/aliases", new { alias = "s-207" }), HttpStatusCode.Conflict);
        var removed = await OkAsync(await Client.DeleteAsync($"/api/halls/{id}/aliases/{Uri.EscapeDataString("Sample N1")}"));
        Assert.Equal(0, removed.GetProperty("aliases").GetArrayLength());
    }
}
