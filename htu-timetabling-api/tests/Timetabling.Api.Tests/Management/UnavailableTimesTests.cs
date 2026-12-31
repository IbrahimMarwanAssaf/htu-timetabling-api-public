using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Infrastructure.Solving;

namespace Timetabling.Api.Tests.Management;

/// <summary>FE-05: the administrator enters the unavailable times of an instructor per term (FR-013, HC-006, D-25).</summary>
public partial class ManagementEndpointsTests
{
    private static string[] Times(JsonElement list) =>
        list.EnumerateArray().Select(t => $"{t.GetProperty("day").GetString()} {t.GetProperty("slot").GetInt32()}").ToArray();

    [DbFact]
    public async Task Unavailable_times_are_replaced_as_a_whole_and_reach_the_solvers_and_the_evaluator()
    {
        var id = await NewInstructorAsync("Sample data: Unavailable Test");
        var url = $"/api/instructors/{id}/unavailable-times";
        Assert.Empty(Times(await Client.GetFromJsonAsync<JsonElement>($"{url}?termId={TermId}")));

        // Entered in any order and twice; answered once each, in the order of the week.
        var saved = await OkAsync(await Client.PutAsJsonAsync(url, new { termId = TermId, times = new[]
        {
            new { day = "Wed", slot = 3 }, new { day = "Sat", slot = 1 }, new { day = "Wed", slot = 2 }, new { day = "Wed", slot = 3 },
        } }));
        Assert.Equal(["Sat 1", "Wed 2", "Wed 3"], Times(saved));

        await using (var db = new TestDatabase().CreateContext())
        {
            Assert.True(await db.InstructorUnavailabilities.Where(u => u.InstructorId == id).AllAsync(u => u.Approved));   // D-25
            var instance = await new ProblemInstanceBuilder(db).BuildAsync(TermId);
            Assert.Equal([(TeachingDays.Sat, 1), (TeachingDays.Wed, 2), (TeachingDays.Wed, 3)], instance.Instructors.Single(i => i.Id == id).Unavailable.Order());
        }

        // One removed, one added, one kept; another term is not touched.
        Assert.Equal(["Sun 6", "Wed 2"], Times(await OkAsync(await Client.PutAsJsonAsync(url,
            new { termId = TermId, times = new[] { new { day = "Wed", slot = 2 }, new { day = "Sun", slot = 6 } } }))));
        var other = (await Client.GetFromJsonAsync<JsonElement>("/api/terms")).EnumerateArray().Select(t => t.GetProperty("id").GetInt32()).First(t => t != TermId);
        Assert.Empty(Times(await Client.GetFromJsonAsync<JsonElement>($"{url}?termId={other}")));

        Assert.Empty(Times(await OkAsync(await Client.PutAsJsonAsync(url, new { termId = TermId, times = Array.Empty<object>() }))));
        Assert.Empty(Times(await Client.GetFromJsonAsync<JsonElement>($"{url}?termId={TermId}")));
    }

    [DbFact]
    public async Task Wrong_unavailable_times_are_refused_and_change_nothing()
    {
        var id = await NewInstructorAsync("Sample data: Unavailable Refused");
        var url = $"/api/instructors/{id}/unavailable-times";
        await OkAsync(await Client.PutAsJsonAsync(url, new { termId = TermId, times = new[] { new { day = "Mon", slot = 1 } } }));

        object[] wrong =
        [
            new { termId = TermId, times = new[] { new { day = "Fri", slot = 1 } } },              // no teaching day
            new { termId = TermId, times = new[] { new { day = "Sun, Wed", slot = 1 } } },         // a pair is not one day
            new { termId = TermId, times = new[] { new { day = "None", slot = 1 } } },
            new { termId = TermId, times = new[] { new { day = "Sun", slot = 0 } } },
            new { termId = TermId, times = new[] { new { day = "Sun", slot = 7 } } },
            new { termId = TermId, times = new[] { new { day = "Sun" } } },
            new { termId = TermId },
            new { termId = 999999, times = Array.Empty<object>() },
        ];
        foreach (var body in wrong) await AssertProblemAsync(await Client.PutAsJsonAsync(url, body), HttpStatusCode.BadRequest);
        Assert.Equal(["Mon 1"], Times(await Client.GetFromJsonAsync<JsonElement>($"{url}?termId={TermId}")));

        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"/api/instructors/999999/unavailable-times?termId={TermId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"{url}?termId=999999")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.PutAsJsonAsync("/api/instructors/999999/unavailable-times", new { termId = TermId, times = Array.Empty<object>() })).StatusCode);
    }
}
