using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;

namespace Timetabling.Api.Tests;

/// <summary>
/// The data-quality check of a term (FR-023, RPT-012, D-83; contract part C), on sample data with one mistake per rule.
/// The database starts empty (only the seeded halls, slots, patterns and rank limits) and is emptied again.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class DataQualityTests(TestDatabase database) : IAsyncLifetime
{
    private TestApiFactory? factory;
    private readonly Term term = new() { Name = "Sample Fall", Kind = TermKind.Fall, AcademicYearStart = 2026 };
    private readonly CourseGroup fine = Course("Fine"), big = Course("Big"), nobody = Course("Nobody"), tooLarge = Course("Too large"), twin = Course("Twin", "Sample fine");
    private readonly Instructor teacher = new() { Name = "Sample teacher", Rank = Rank.AssistantInstructor }, idle = new() { Name = "Sample idle", Rank = Rank.Lecturer };

    private static CourseGroup Course(string label, string? title = null) =>
        new() { Label = label, Title = title ?? $"Sample {label.ToLowerInvariant()}", SectionLimit = 24, Codes = [new() { Code = $"S-{label}" }] };

    public async Task InitializeAsync()
    {
        if (TestDatabase.ConnectionString is null) return;
        await database.ResetAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        factory = new TestApiFactory();
        await using var db = database.CreateContext();
        db.AddRange(term, fine, big, nobody, tooLarge, twin, teacher, idle);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (factory is null) return;
        await factory.DisposeAsync();
        await database.ResetAsync();
    }

    private async Task<JsonElement> CheckAsync(string role = "Admin")
    {
        var client = factory!.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, role);
        return await client.GetFromJsonAsync<JsonElement>($"/api/terms/{term.Id}/data-quality");
    }

    private static List<(string Code, string Severity, string? Rule, string Entity, string? Name, string Message)> Items(JsonElement answer) =>
        answer.GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("code").GetString()!, i.GetProperty("severity").GetString()!, i.GetProperty("ruleId").GetString(),
            i.GetProperty("entity").GetString()!, i.GetProperty("entityName").GetString(), i.GetProperty("message").GetString()!)).ToList();

    [DbFact]
    public async Task An_empty_term_and_an_unknown_term()
    {
        var item = Assert.Single(Items(await CheckAsync()), i => i.Severity == "Error");
        Assert.Equal(("NO_SECTIONS", "FR-012", "Term", "Sample Fall"), (item.Code, item.Rule, item.Entity, item.Name));
        Assert.Equal(HttpStatusCode.NotFound, (await factory!.CreateClient().GetAsync("/api/terms/999999/data-quality")).StatusCode);
    }

    [DbFact]
    public async Task Every_mistake_in_the_data_is_listed_with_its_rule()
    {
        await using (var db = database.CreateContext())
        {
            Offering Offer(CourseGroup g, int? size = null) => new() { TermId = term.Id, CourseGroupId = g.Id, Sections = [new() { Number = 1, PlanningSize = size }] };
            db.AddRange(Offer(fine), Offer(big, 500), Offer(nobody), Offer(tooLarge, 25), Offer(twin));
            foreach (var g in new[] { fine, big, tooLarge, twin })
                db.Add(new Eligibility { InstructorId = teacher.Id, CourseGroupId = g.Id, TermId = term.Id, Source = EligibilitySource.Ticked });
            db.Add(new InstructorPreference { InstructorId = teacher.Id, TermId = term.Id, PreferredSlots = [1] });
            db.Add(new InstructorUnavailability { InstructorId = teacher.Id, TermId = term.Id, Day = TeachingDays.Sun, SlotIndex = 1, Approved = false });
            foreach (var day in new[] { TeachingDays.Sat, TeachingDays.Sun, TeachingDays.Mon, TeachingDays.Tue, TeachingDays.Wed, TeachingDays.Thu })
                for (var slot = 1; slot <= 6; slot++)
                    db.Add(new InstructorUnavailability { InstructorId = idle.Id, TermId = term.Id, Day = day, SlotIndex = slot, Approved = true });
            db.Add(new RemovedImportItem { Kind = RemovedItemKind.EligibleCourse, InstructorId = teacher.Id, CourseGroupId = nobody.Id, TermId = term.Id, TickedInForm = true, RemovedAt = DateTimeOffset.UtcNow });
            db.Add(new Instructor { Name = "X3", Rank = Rank.Lecturer });
            db.Add(new Instructor { Name = "Sample person", Rank = Rank.Lecturer, Aliases = [new() { Alias = "sample  TEACHER" }] });
            db.Add(new Hall { Code = "X1", Capacity = 30 });
            await db.Set<CourseCode>().Where(c => c.CourseGroupId == nobody.Id).ExecuteDeleteAsync();
            await db.SaveChangesAsync();
        }
        var answer = await CheckAsync();
        var items = Items(answer);
        void Has(string code, string severity, string rule, string entity, string name) =>
            Assert.True(items.Any(i => (i.Code, i.Severity, i.Rule, i.Entity, i.Name) == (code, severity, rule, entity, name)), $"{code} {name} is missing:\n{string.Join("\n", items)}");

        Has("NO_POSSIBLE_HALL", "Error", "HC-004", "Section", "Big 1");
        Has("SECTION_TOO_LARGE", "Error", "HC-011", "Section", "Too large 1");
        Has("NO_ELIGIBLE_INSTRUCTOR", "Warning", "HC-009", "Course", "Nobody");
        Has("COURSE_WITHOUT_CODE", "Warning", "D-13", "Course", "Nobody");
        Has("DUPLICATE_COURSE", "Warning", "D-13", "Course", "Fine");
        Has("NO_FORM_ANSWERS", "Info", "D-29", "Instructor", "Sample idle");
        Has("NO_OFFERED_COURSE", "Warning", "HC-009", "Instructor", "Sample idle");
        Has("NEVER_AVAILABLE", "Warning", "HC-006", "Instructor", "Sample idle");
        Has("UNAVAILABLE_NOT_APPROVED", "Warning", "D-25", "Instructor", "Sample teacher");
        Has("TICKED_BUT_REMOVED", "Info", "D-55", "Instructor", "Sample teacher");
        Has("DUPLICATE_INSTRUCTOR", "Warning", "DATA-020", "Instructor", "Sample person");
        Has("PLACEHOLDER_NAME", "Warning", "FR-058", "Instructor", "X3");
        Has("PLACEHOLDER_NAME", "Warning", "D-18", "Hall", "X1");
        Assert.DoesNotContain(items, i => i.Name is "Fine 1" or "Twin 1");
        Assert.Equal(items.Count(i => i.Severity == "Error"), answer.GetProperty("errors").GetInt32());
        Assert.Equal(items.Count(i => i.Severity == "Warning"), answer.GetProperty("warnings").GetInt32());
        Assert.Equal(["Error", "Warning", "Info"], items.Select(i => i.Severity).Distinct());

        // It warns and never blocks: a run of this term is still accepted (D-83).
        using var run = await factory!.CreateClient().PostAsJsonAsync("/api/runs", new { termId = term.Id, engine = "CpSat", timeLimitSeconds = 1, workers = 1 });
        Assert.Equal(HttpStatusCode.Accepted, run.StatusCode);
        var id = (await run.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        for (var i = 0; i < 100; i++)   // let it end before the database is reset
        {
            var status = (await factory.CreateClient().GetFromJsonAsync<JsonElement>($"/api/runs/{id}")).GetProperty("status").GetString();
            if (status is not ("Queued" or "Running")) break;
            await Task.Delay(100);
        }
    }

    /// <summary>HC-014, HC-010: locks that no run can keep. The Dean gets no item, and no name, of a Draft (D-51).</summary>
    [DbFact]
    public async Task Impossible_locks_are_listed_but_not_shown_to_the_Dean()
    {
        await using (var db = database.CreateContext())
        {
            var limit = await db.RankLimits.SingleAsync(r => r.Rank == teacher.Rank);
            var offering = new Offering { TermId = term.Id, CourseGroupId = fine.Id, Sections = Enumerable.Range(1, limit.MaxSections + 1).Select(n => new Section { Number = n }).ToList() };
            var pattern = (await db.DayPatterns.FirstAsync(p => p.ForFallSpring && p.SessionDay == TeachingDays.None)).Id;
            var halls = await db.Halls.OrderBy(h => h.Id).Take(2).Select(h => h.Id).ToListAsync();
            db.AddRange(offering, new Eligibility { InstructorId = teacher.Id, CourseGroupId = fine.Id, TermId = term.Id, Source = EligibilitySource.Ticked });
            await db.SaveChangesAsync();
            db.Add(new TimetableVersion
            {
                Id = Guid.NewGuid(), TermId = term.Id, Name = "Sample secret draft", Origin = VersionOrigin.Import, CreatedAt = DateTimeOffset.UtcNow,
                Assignments = offering.Sections.Select((s, n) => new Assignment
                {
                    // All instructors are locked; only the first two sections also have time and hall locked, at the same time in the same hall.
                    SectionId = s.Id, DayPatternId = pattern, StartSlot = n < 2 ? 1 : 2, HallId = halls[n < 2 ? 0 : 1], InstructorId = teacher.Id,
                    LockInstructor = true, LockTime = n < 2, LockHall = n < 2,
                }).ToList(),
            });
            await db.SaveChangesAsync();
        }
        var locks = Items(await CheckAsync()).Where(i => i.Code == "LOCK_CONFLICT").ToList();
        Assert.All(locks, i => Assert.Contains("Sample secret draft", i.Message));
        Assert.Equal(["HC-001", "HC-002", "HC-010"], locks.Select(i => i.Rule).Order());   // one each: the unlocked times of the others are not blamed
        Assert.Equal(("Instructor", "Sample teacher"), locks.Where(i => i.Rule == "HC-010").Select(i => (i.Entity, i.Name)).Single());

        var dean = await CheckAsync("Dean");
        Assert.DoesNotContain("secret", dean.GetRawText());
        Assert.DoesNotContain(Items(dean), i => i.Code is "LOCK_CONFLICT" or "IMPORTED_WITHOUT_INSTRUCTOR");

        await using (var db = database.CreateContext()) await db.Assignments.ExecuteUpdateAsync(s => s.SetProperty(a => a.InstructorId, (int?)null).SetProperty(a => a.LockInstructor, false));
        Assert.Contains(Items(await CheckAsync()), i => i.Code == "IMPORTED_WITHOUT_INSTRUCTOR" && i.Severity == "Info" && i.Rule == "FR-058");
    }

    [DbFact]
    public async Task Carried_over_answers_and_a_term_without_eligible_courses()
    {
        await using (var db = database.CreateContext())
        {
            var earlier = new Term { Name = "Sample earlier Fall", Kind = TermKind.Fall, AcademicYearStart = 2025 };
            db.Add(earlier);
            await db.SaveChangesAsync();
            db.AddRange(new Offering { TermId = term.Id, CourseGroupId = fine.Id, Sections = [new() { Number = 1 }] },
                new InstructorPreference { InstructorId = teacher.Id, TermId = term.Id, CarriedFromTermId = earlier.Id });
            await db.SaveChangesAsync();
        }
        var items = Items(await CheckAsync());
        Assert.Contains(items, i => i.Code == "OLD_FORM_ANSWERS" && i.Rule == "D-55" && i.Message.Contains("Sample earlier Fall"));
        Assert.Single(items, i => i.Code == "NO_ELIGIBILITY" && i.Entity == "Term");      // one item instead of one per course and person (D-61)
        Assert.DoesNotContain(items, i => i.Code is "NO_ELIGIBLE_INSTRUCTOR" or "NO_OFFERED_COURSE");
    }
}
