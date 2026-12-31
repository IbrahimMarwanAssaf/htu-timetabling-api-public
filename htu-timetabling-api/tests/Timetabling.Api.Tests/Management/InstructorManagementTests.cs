using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Timetabling.Api.Tests.Management;

/// <summary>FE-05: instructors (FR-051, D-21, D-45), overrides (FR-055, D-22) and admin-allowed courses (D-23, D-48, HC-009).</summary>
public partial class ManagementEndpointsTests
{
    private async Task<int> NewInstructorAsync(string name, string rank = "Lecturer")
    {
        var created = await OkAsync(await Client.PostAsJsonAsync("/api/instructors", new { name, rank }), HttpStatusCode.Created);
        return created.GetProperty("id").GetInt32();
    }

    [DbFact]
    public async Task Instructor_is_added_edited_and_deactivated()
    {
        var created = await OkAsync(await Client.PostAsJsonAsync("/api/instructors",
            new { name = "Sample data: Test Lecturer", rank = "Lecturer", availableInSummer = false }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetInt32();
        Assert.True(created.GetProperty("isActive").GetBoolean());
        Assert.Equal(5, created.GetProperty("rankMaxSections").GetInt32());              // §12.4: Lecturer 5/3
        Assert.Equal(3, created.GetProperty("maxSubjects").GetInt32());

        // Duplicate name (409) and an undefined rank (400).
        await AssertProblemAsync(await Client.PostAsJsonAsync("/api/instructors", new { name = "sample data: test lecturer", rank = "Lecturer" }),
            HttpStatusCode.Conflict);
        await AssertProblemAsync(await Client.PostAsJsonAsync("/api/instructors", new { name = "Sample data: X", rank = 99 }),
            HttpStatusCode.BadRequest);

        // D-45: the administrator corrects the rank; the limits follow (§12.4: Associate Professor 4/2).
        var edited = await OkAsync(await Client.PutAsJsonAsync($"/api/instructors/{id}",
            new { name = "Sample data: Test Professor", rank = "AssociateProfessor", availableInSummer = true, isActive = true }));
        Assert.Equal("AssociateProfessor", edited.GetProperty("rank").GetString());
        Assert.Equal(4, edited.GetProperty("maxSections").GetInt32());
        Assert.Equal(2, edited.GetProperty("maxSubjects").GetInt32());
        Assert.True(edited.GetProperty("availableInSummer").GetBoolean());

        var deactivated = await OkAsync(await Client.PostAsync($"/api/instructors/{id}/deactivate", null));
        Assert.False(deactivated.GetProperty("isActive").GetBoolean());
        var list = await Client.GetFromJsonAsync<JsonElement>("/api/instructors");
        Assert.False(list.EnumerateArray().Single(i => i.GetProperty("id").GetInt32() == id).GetProperty("isActive").GetBoolean());

        Assert.Equal(HttpStatusCode.NotFound, (await Client.PostAsync("/api/instructors/999999/deactivate", null)).StatusCode);
    }

    [DbFact]
    public async Task Overrides_follow_FR055_and_D22()
    {
        var id = await NewInstructorAsync("Sample data: Override Test", "Professor");   // §12.4: 3 sections, 2 subjects

        var set = await OkAsync(await Client.PutAsJsonAsync($"/api/instructors/{id}/overrides", new { maxSections = 4, maxSubjects = 3, minSections = 1 }));
        Assert.Equal(4, set.GetProperty("maxSections").GetInt32());
        Assert.Equal(3, set.GetProperty("maxSubjects").GetInt32());
        Assert.Equal(1, set.GetProperty("minSectionsOverride").GetInt32());
        Assert.Equal(3, set.GetProperty("rankMaxSections").GetInt32());

        // D-22: the minimum can only be lowered (2 in Fall/Spring).
        await AssertRuleAsync(await Client.PutAsJsonAsync($"/api/instructors/{id}/overrides", new { minSections = 3 }), "SC-022", "MinSections");
        // A minimum above the instructor's maximum can never be met (HC-010).
        await AssertRuleAsync(await Client.PutAsJsonAsync($"/api/instructors/{id}/overrides", new { maxSections = 1, minSections = 2 }), "HC-010", "MinSections");
        // Negative values are malformed.
        await AssertProblemAsync(await Client.PutAsJsonAsync($"/api/instructors/{id}/overrides", new { maxSections = -1 }), HttpStatusCode.BadRequest);

        var cleared = await OkAsync(await Client.PutAsJsonAsync($"/api/instructors/{id}/overrides", new { }));
        Assert.Equal(3, cleared.GetProperty("maxSections").GetInt32());
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("minSectionsOverride").ValueKind);
    }

    [DbFact]
    public async Task Aliases_are_unique()
    {
        var a = await NewInstructorAsync("Sample data: Alias Owner");
        var b = await NewInstructorAsync("Sample data: Other Person");

        var added = await OkAsync(await Client.PostAsJsonAsync($"/api/instructors/{a}/aliases", new { alias = "Sample alias" }));
        Assert.Contains("Sample alias", added.GetProperty("aliases").EnumerateArray().Select(x => x.GetString()));
        await AssertProblemAsync(await Client.PostAsJsonAsync($"/api/instructors/{b}/aliases", new { alias = "sample ALIAS" }), HttpStatusCode.Conflict);
        await AssertProblemAsync(await Client.PostAsJsonAsync($"/api/instructors/{a}/aliases", new { alias = "Sample data: Other Person" }), HttpStatusCode.Conflict);
        // A new name may not be another instructor's alias either.
        await AssertProblemAsync(await Client.PostAsJsonAsync("/api/instructors", new { name = "Sample alias", rank = "Lecturer" }), HttpStatusCode.Conflict);

        var removed = await OkAsync(await Client.DeleteAsync($"/api/instructors/{a}/aliases/{Uri.EscapeDataString("Sample alias")}"));
        Assert.Equal(0, removed.GetProperty("aliases").GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await Client.DeleteAsync($"/api/instructors/{a}/aliases/nothing")).StatusCode);
    }

    [DbFact]
    public async Task Admin_allowed_courses_are_added_and_removed()
    {
        var instructors = await Client.GetFromJsonAsync<JsonElement>($"/api/instructors?termId={TermId}");
        var ticked = instructors.EnumerateArray().First(i => i.GetProperty("eligibility").EnumerateArray().Any(e => e.GetProperty("source").GetString() == "Ticked"));
        var id = ticked.GetProperty("id").GetInt32();
        var eligible = ticked.GetProperty("eligibility").EnumerateArray().Select(e => e.GetProperty("courseGroupId").GetInt32()).ToHashSet();
        var tickedGroup = ticked.GetProperty("eligibility").EnumerateArray().First(e => e.GetProperty("source").GetString() == "Ticked")
            .GetProperty("courseGroupId").GetInt32();
        var groups = await Client.GetFromJsonAsync<JsonElement>("/api/course-groups");
        var other = groups.EnumerateArray().Select(g => g.GetProperty("id").GetInt32()).First(g => !eligible.Contains(g));

        // D-23, D-48: the administrator allows a course the instructor did not tick or teach.
        var list = await OkAsync(await Client.PostAsJsonAsync($"/api/instructors/{id}/eligibility", new { termId = TermId, courseGroupId = other }),
            HttpStatusCode.Created);
        var entry = list.EnumerateArray().Single(e => e.GetProperty("courseGroupId").GetInt32() == other);
        Assert.Equal("AllowedByAdmin", entry.GetProperty("source").GetString());
        Assert.True(entry.GetProperty("editable").GetBoolean());
        await AssertProblemAsync(await Client.PostAsJsonAsync($"/api/instructors/{id}/eligibility", new { termId = TermId, courseGroupId = other }),
            HttpStatusCode.Conflict);
        await AssertProblemAsync(await Client.PostAsJsonAsync($"/api/instructors/{id}/eligibility", new { termId = 999999, courseGroupId = other }),
            HttpStatusCode.BadRequest);

        var afterRemove = await OkAsync(await Client.DeleteAsync($"/api/instructors/{id}/eligibility?termId={TermId}&courseGroupId={other}"));
        Assert.DoesNotContain(afterRemove.EnumerateArray(), e => e.GetProperty("courseGroupId").GetInt32() == other);

        // D-55: every entry can be removed; NewTermStartTests removes ticked and taught-before ones.
        var shown = await OkAsync(await Client.GetAsync($"/api/instructors/{id}/eligibility?termId={TermId}"));
        Assert.Contains(shown.EnumerateArray(), e => e.GetProperty("courseGroupId").GetInt32() == tickedGroup && e.GetProperty("editable").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound,
            (await Client.DeleteAsync($"/api/instructors/{id}/eligibility?termId={TermId}&courseGroupId={other}")).StatusCode);
    }
}
