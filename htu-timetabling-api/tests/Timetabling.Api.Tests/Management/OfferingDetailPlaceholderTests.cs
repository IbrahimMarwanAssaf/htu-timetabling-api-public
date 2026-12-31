using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Timetabling.Domain.Entities;

namespace Timetabling.Api.Tests.Management;

/// <summary>
/// HC-029, FR-056: the answer to adding a course or changing its number of sections marks a placeholder the same way as
/// the offering list, so the screen need not load the list again. Sample data in an empty database.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class OfferingDetailPlaceholderTests(TestDatabase database) : IAsyncLifetime
{
    private TestApiFactory? factory;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (factory is null) return;
        await factory.DisposeAsync();
        await database.ResetAsync();
    }

    [DbFact]
    public async Task Adding_and_resizing_answer_with_the_same_placeholder_fields_as_the_list()
    {
        await database.ResetAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        factory = new TestApiFactory();
        var client = factory.CreateClient();
        int termId, agreed, added, own;
        await using (var db = database.CreateContext())
        {
            var term = new Term { Name = "Sample term", Kind = Domain.TermKind.Fall, AcademicYearStart = 2026 };
            CourseGroup[] courses =
            [
                new() { Label = "Sample agreed", Title = "Sample placeholder", SectionLimit = 24, IsPlaceholder = true },
                new() { Label = "Sample added", Title = "Sample placeholder", SectionLimit = 24, IsPlaceholder = true },
                new() { Label = "Sample own", Title = "Sample course", SectionLimit = 24 },
            ];
            db.Add(term);
            db.AddRange(courses);
            await db.SaveChangesAsync();
            (termId, agreed, added, own) = (term.Id, courses[0].Id, courses[1].Id, courses[2].Id);
            db.Add(new Offering
            {
                TermId = termId, CourseGroupId = agreed,
                Sections = [new() { Number = 1, Placeholder = new PlaceholderEvent { DayPatternId = 1, StartSlot = 2, HallId = 3 } }],
            });
            await db.SaveChangesAsync();
        }

        // The section with an agreed time and hall keeps them in the answer; the new one has none.
        var resized = await ReadAsync(await client.PutAsJsonAsync($"/api/offerings/{termId}/{agreed}/section-count", new { count = 2 }), HttpStatusCode.OK);
        Assert.True(resized.GetProperty("isPlaceholder").GetBoolean());
        var sections = resized.GetProperty("sections");
        Assert.Equal("""{"dayPatternId":1,"startSlot":2,"sessionSlot":null,"hallId":3}""", sections[0].GetProperty("placeholder").GetRawText());
        Assert.Equal(JsonValueKind.Null, sections[1].GetProperty("placeholder").ValueKind);

        var created = await ReadAsync(await client.PostAsJsonAsync($"/api/offerings/{termId}", new { courseGroupId = added, sectionCount = 1 }), HttpStatusCode.Created);
        Assert.True(created.GetProperty("isPlaceholder").GetBoolean());
        var ordinary = await ReadAsync(await client.PostAsJsonAsync($"/api/offerings/{termId}", new { courseGroupId = own, sectionCount = 1 }), HttpStatusCode.Created);
        Assert.False(ordinary.GetProperty("isPlaceholder").GetBoolean());

        var list = (await client.GetFromJsonAsync<JsonElement>($"/api/offerings/{termId}")).EnumerateArray().ToList();
        Assert.Equal(3, list.Count);
        foreach (var row in list)
        {
            var detail = await client.GetFromJsonAsync<JsonElement>($"/api/offerings/{termId}/{row.GetProperty("courseGroupId").GetInt32()}");
            Assert.Equal(row.GetProperty("isPlaceholder").GetBoolean(), detail.GetProperty("isPlaceholder").GetBoolean());
            Assert.Equal(row.GetProperty("sections").GetRawText(), detail.GetProperty("sections").GetRawText());
        }
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage r, HttpStatusCode expected)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == expected, $"Expected {expected}, got {r.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }
}
