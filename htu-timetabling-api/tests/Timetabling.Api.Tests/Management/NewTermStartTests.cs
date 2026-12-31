using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Tests.Import;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Import.Form;
using Timetabling.Infrastructure.Import.Reference;

namespace Timetabling.Api.Tests.Management;

/// <summary>
/// D-55 and D-61 (what a new term starts with) and D-56 (Summer availability). The D-55 and D-61 tests use their own
/// sample instructors and far-away terms, so they don't touch the imported data.
/// </summary>
public partial class ManagementEndpointsTests
{
    private async Task<List<(string Label, string Source, string? From)>> EligibleAsync(int instructorId, int termId) =>
        (await Client.GetFromJsonAsync<JsonElement>($"/api/instructors/{instructorId}/eligibility?termId={termId}")).EnumerateArray()
            .Select(e =>
            {
                Assert.True(e.GetProperty("editable").GetBoolean());
                return (e.GetProperty("label").GetString()!, e.GetProperty("source").GetString()!, e.GetProperty("carriedFromTerm").GetString());
            }).ToList();

    private async Task<JsonElement> FormAnswerAsync(int instructorId, int termId) =>
        (await Client.GetFromJsonAsync<JsonElement>($"/api/instructors/form-answers?termId={termId}")).EnumerateArray()
            .Single(a => a.GetProperty("instructorId").GetInt32() == instructorId);

    private Task<JsonElement> RemovedCoursesAsync(int instructorId, int termId) =>
        Client.GetFromJsonAsync<JsonElement>($"/api/instructors/{instructorId}/removed-courses?termId={termId}");

    private Task<HttpResponseMessage> RemoveEligibleAsync(int instructorId, int termId, int courseId) =>
        Client.DeleteAsync($"/api/instructors/{instructorId}/eligibility?termId={termId}&courseGroupId={courseId}");

    private static async Task ImportFormAsync(Term term, ImportReference reference, string path, ImportReport report)
    {
        await using var db = new TestDatabase().CreateContext();
        report.Merge(await new FormImporter(db, reference).ImportAsync(term, path, new Dictionary<string, Rank>()));
    }

    [DbFact]
    public async Task New_term_starts_with_D55_eligibility_and_answers_and_the_new_form_replaces_them()
    {
        const string nameA = "Sample data: Carry A", nameB = "Sample data: Carry B";
        int a = await NewInstructorAsync(nameA), b = await NewInstructorAsync(nameB), c = await NewInstructorAsync("Sample data: Carry C");
        int fall = await CreateTermAsync("Fall", 2060), spring = await CreateTermAsync("Spring", 2060);
        var courses = (await Client.GetFromJsonAsync<JsonElement>("/api/course-groups")).EnumerateArray().Take(9)
            .Select(g => (Id: g.GetProperty("id").GetInt32(), Label: g.GetProperty("label").GetString()!)).ToArray();
        var (imported, published, draft, approved, allowed, oldTick, newTick, removed, removedTick) =
            (courses[0], courses[1], courses[2], courses[3], courses[4], courses[5], courses[6], courses[7], courses[8]);

        await using (var db = new TestDatabase().CreateContext())
        {
            var pattern = (await db.DayPatterns.FirstAsync()).Id;
            var sections = courses.ToDictionary(x => x.Id, _ => new Section { Number = 1 });
            db.Offerings.AddRange(courses.Select(x => new Offering { TermId = fall, CourseGroupId = x.Id, Sections = [sections[x.Id]] }));
            TimetableVersion Version(VersionOrigin origin, VersionStatus status, params int[] taught) => new()
            {
                Id = Guid.NewGuid(), TermId = fall, Name = $"Sample data: {origin} {status}", Origin = origin, Status = status, CreatedAt = DateTimeOffset.UtcNow,
                Assignments = taught.Select(g => new Assignment { Section = sections[g], DayPatternId = pattern, StartSlot = 1, InstructorId = a }).ToList(),
            };
            db.TimetableVersions.AddRange(
                Version(VersionOrigin.Import, VersionStatus.Draft, imported.Id, removed.Id),
                Version(VersionOrigin.CpSat, VersionStatus.Published, published.Id),
                Version(VersionOrigin.Manual, VersionStatus.Draft, draft.Id),
                Version(VersionOrigin.CpSat, VersionStatus.Approved, approved.Id));
            Eligibility Entry(int instructor, int course, EligibilitySource source, int term) =>
                new() { InstructorId = instructor, CourseGroupId = course, Source = source, TermId = term };
            db.Eligibilities.AddRange(
                Entry(a, allowed.Id, EligibilitySource.AllowedByAdmin, fall),
                Entry(a, removed.Id, EligibilitySource.TaughtBefore, fall), Entry(a, removed.Id, EligibilitySource.Ticked, fall),
                Entry(a, oldTick.Id, EligibilitySource.Ticked, fall),                       // not the latest form
                Entry(a, newTick.Id, EligibilitySource.Ticked, spring), Entry(a, removed.Id, EligibilitySource.Ticked, spring),
                Entry(b, oldTick.Id, EligibilitySource.Ticked, fall));
            db.InstructorPreferences.AddRange(
                new InstructorPreference { InstructorId = a, TermId = fall, PreferredSlots = [1] },
                new InstructorPreference { InstructorId = a, TermId = spring, PreferredSlots = [2, 3], OkWithSaturday = false, Priority = PreferencePriority.Course },
                new InstructorPreference { InstructorId = b, TermId = fall, PreferredSlots = [4] });
            db.InstructorUnavailabilities.Add(new InstructorUnavailability { InstructorId = a, TermId = spring, Day = TeachingDays.Mon, SlotIndex = 1, Approved = true });
            await db.SaveChangesAsync();
        }
        // The administrator removes a course that was both ticked and taught: both entries go.
        var left = await OkAsync(await RemoveEligibleAsync(a, fall, removed.Id));
        Assert.DoesNotContain(left.EnumerateArray(), e => e.GetProperty("courseGroupId").GetInt32() == removed.Id);

        // D-61: the term has its start as soon as it is created; pre-filling adds nothing a second time.
        var created = await OkAsync(await PostTermAsync("Fall", 2061), HttpStatusCode.Created);
        var next = created.GetProperty("id").GetInt32();
        var start = created.GetProperty("start");
        Assert.Equal(2, start.GetProperty("instructorsWithCarriedAnswers").GetInt32() - await ImportedAnswersAsync());
        var atCreation = await EligibleAsync(a, next);
        Assert.All((await OkAsync(await PrefillAsync(next))).GetProperty("start").EnumerateObject(), p => Assert.Equal(0, p.Value.GetInt32()));
        Assert.Equal(atCreation, await EligibleAsync(a, next));

        // Imported and Published timetables count as taught before; Draft and Approved don't. The removed course stays away.
        var entries = await EligibleAsync(a, next);
        Assert.Equal(new (string, string, string?)[]
            {
                (imported.Label, "TaughtBefore", null), (published.Label, "TaughtBefore", null),
                (allowed.Label, "AllowedByAdmin", "Fall 2060/61"), (newTick.Label, "Ticked", "Spring 2060/61"),
            }.Order(), entries.Order());
        Assert.True(start.GetProperty("skippedRemoved").GetInt32() >= 1);       // other tests may have removed courses too
        var tombstone = Assert.Single((await RemovedCoursesAsync(a, next)).EnumerateArray());
        Assert.Equal("Fall 2060/61", tombstone.GetProperty("removedInTerm").GetString());
        Assert.Equal("test", tombstone.GetProperty("removedBy").GetString());
        Assert.False(tombstone.GetProperty("tickedInForm").GetBoolean());

        // Answers come from each instructor's latest earlier term; C never answered; unavailable times stay behind.
        var answerA = await FormAnswerAsync(a, next);
        Assert.Equal("CarriedOver", answerA.GetProperty("status").GetString());
        Assert.Equal("Spring 2060/61", answerA.GetProperty("carriedFromTerm").GetString());
        Assert.Equal([2, 3], answerA.GetProperty("preferredSlots").EnumerateArray().Select(s => s.GetInt32()));
        Assert.False(answerA.GetProperty("okWithSaturday").GetBoolean());
        Assert.Equal("Course", answerA.GetProperty("priority").GetString());
        Assert.Equal("Fall 2060/61", (await FormAnswerAsync(b, next)).GetProperty("carriedFromTerm").GetString());
        Assert.Equal("Missing", (await FormAnswerAsync(c, next)).GetProperty("status").GetString());
        await using (var db = new TestDatabase().CreateContext())
            Assert.False(await db.InstructorUnavailabilities.AnyAsync(u => u.TermId == next));

        // The administrator also removes a course in the new term itself, then A's new form arrives and ticks both removed courses.
        await OkAsync(await Client.PostAsJsonAsync($"/api/instructors/{a}/eligibility", new { termId = next, courseGroupId = removedTick.Id }), HttpStatusCode.Created);
        await OkAsync(await RemoveEligibleAsync(a, next, removedTick.Id));
        var reference = ImportReference.Load() with
        {
            FormNameToInstructor = new() { ["Sample form name"] = nameA },
            FormCourseTitles = courses.ToDictionary(x => $"Title {x.Id}", x => (string?)x.Label),
            FormSpecialTopics = [],
        };
        var path = Path.Combine(Path.GetTempPath(), $"htu-form-{Guid.NewGuid():N}.xlsx");
        var report = new ImportReport();
        try
        {
            using (var wb = new XLWorkbook())
            {
                var ws = wb.AddWorksheet(FormImporter.Sheet);
                string[] row = ["", "Sample form name", $"Title {draft.Id}, Title {removed.Id}, Title {removedTick.Id}", "08:30 - 10:00", "Yes", "Time"];
                for (var i = 0; i < row.Length; i++) ws.Cell(2, i + 1).Value = row[i];
                wb.SaveAs(path);
            }
            Term term;
            await using (var db = new TestDatabase().CreateContext()) term = await db.Terms.AsNoTracking().SingleAsync(t => t.Id == next);
            await ImportFormAsync(term, reference, path, report);
            await ImportFormAsync(term, reference, path, new ImportReport());            // repeatable
        }
        finally
        {
            File.Delete(path);
        }

        // All of A's carried answers are replaced, ticks included; taught-before and allowed courses stay.
        Assert.Equal(new (string, string, string?)[]
            {
                (imported.Label, "TaughtBefore", null), (published.Label, "TaughtBefore", null),
                (allowed.Label, "AllowedByAdmin", "Fall 2060/61"), (draft.Label, "Ticked", null),
            }.Order(), (await EligibleAsync(a, next)).Order());
        answerA = await FormAnswerAsync(a, next);
        Assert.Equal("Answered", answerA.GetProperty("status").GetString());
        Assert.Equal([1], answerA.GetProperty("preferredSlots").EnumerateArray().Select(s => s.GetInt32()));
        // Ticked again although removed: reported and shown, not added.
        Assert.Equal(new[] { removed.Id, removedTick.Id }.Order(),
            answerA.GetProperty("removedButTicked").EnumerateArray().Select(x => x.GetProperty("courseGroupId").GetInt32()).Order());
        Assert.All((await RemovedCoursesAsync(a, next)).EnumerateArray(), r => Assert.True(r.GetProperty("tickedInForm").GetBoolean()));
        Assert.Contains(report.Issues, i => i.Kind == RemovalRecords.TickedAgainKind && i.Item.Contains($"'{removed.Label}'") && i.Item.EndsWith("in Fall 2060/61"));
        Assert.Contains(report.Issues, i => i.Kind == RemovalRecords.SkippedKind && i.Item.Contains($"'{removedTick.Label}'"));

        // B has not answered: the carried answers are still there.
        Assert.Equal("CarriedOver", (await FormAnswerAsync(b, next)).GetProperty("status").GetString());
        Assert.Equal([(oldTick.Label, "Ticked", "Fall 2060/61")], await EligibleAsync(b, next));

        // The next pre-fill keeps the term in which B answered and the removals; allowing the course ends the removal.
        var later = await CreateTermAsync("Fall", 2062);
        await OkAsync(await PrefillAsync(later));
        Assert.Equal([(oldTick.Label, "Ticked", "Fall 2060/61")], await EligibleAsync(b, later));
        Assert.Equal("Fall 2061/62", (await FormAnswerAsync(a, later)).GetProperty("carriedFromTerm").GetString());
        Assert.Equal(2, (await RemovedCoursesAsync(a, later)).GetArrayLength());
        Assert.DoesNotContain(await EligibleAsync(a, later), e => e.Label == removed.Label);
        await OkAsync(await Client.PostAsJsonAsync($"/api/instructors/{a}/eligibility", new { termId = later, courseGroupId = removed.Id }), HttpStatusCode.Created);
        Assert.Equal(1, (await RemovedCoursesAsync(a, later)).GetArrayLength());
        Assert.Contains((removed.Label, "AllowedByAdmin", (string?)null), await EligibleAsync(a, later));

        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync("/api/instructors/form-answers?termId=999999")).StatusCode);
        await AssertProblemAsync(await Client.GetAsync("/api/instructors/form-answers"), HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"/api/instructors/999999/removed-courses?termId={next}")).StatusCode);
    }

    /// <summary>Instructors with answers who are not a test's sample instructors.</summary>
    private static async Task<int> ImportedAnswersAsync()
    {
        await using var db = new TestDatabase().CreateContext();
        return await db.InstructorPreferences.Where(p => !p.Instructor!.Name.StartsWith("Sample data: ")).Select(p => p.InstructorId).Distinct().CountAsync();
    }

    private async Task<int> AllowAsync(int instructorId, int termId, int courseId)
    {
        await OkAsync(await Client.PostAsJsonAsync($"/api/instructors/{instructorId}/eligibility", new { termId, courseGroupId = courseId }), HttpStatusCode.Created);
        return courseId;
    }

    /// <summary>New course groups, which no imported instructor may teach.</summary>
    private static async Task<int[]> NewCoursesAsync(string prefix, int count)
    {
        await using var db = new TestDatabase().CreateContext();
        var groups = Enumerable.Range(1, count).Select(n => new CourseGroup { Label = $"Sample {prefix}{n}", Title = "Sample data", SectionLimit = 24 }).ToList();
        db.CourseGroups.AddRange(groups);
        await db.SaveChangesAsync();
        return groups.Select(g => g.Id).ToArray();
    }

    private async Task<List<JsonElement>> UncoveredAsync(int termId, bool hasEligibility = true)
    {
        var result = await Client.GetFromJsonAsync<JsonElement>($"/api/offerings/{termId}/without-instructors");
        Assert.Equal(hasEligibility, result.GetProperty("hasEligibility").GetBoolean());
        return result.GetProperty("courses").EnumerateArray().ToList();
    }

    private async Task<int[]> WithoutInstructorsAsync(int termId) =>
        (await UncoveredAsync(termId)).Select(c => c.GetProperty("courseGroupId").GetInt32()).ToArray();

    [DbFact]
    public async Task Past_term_without_stored_eligibility_says_so_instead_of_listing_every_course()
    {
        var past = (await Client.GetFromJsonAsync<JsonElement>("/api/terms")).EnumerateArray()
            .Single(t => t.GetProperty("name").GetString() == "Summer 2025/26").GetProperty("id").GetInt32();
        Assert.NotEmpty(await SectionCountsAsync(past));
        Assert.Empty(await UncoveredAsync(past, hasEligibility: false));
    }

    [DbFact]
    public async Task Term_without_prefill_gets_its_start_and_lists_courses_without_instructors()
    {
        var a = await NewInstructorAsync("Sample data: Start A");
        var fall = await CreateTermAsync("Fall", 2070);
        var c = await NewCoursesAsync("Start", 5);
        var (taught, allowed, ticked, nobody, late) = (c[0], c[1], c[2], c[3], c[4]);
        await using (var db = new TestDatabase().CreateContext())
        {
            var section = new Section { Number = 1 };
            db.Offerings.Add(new Offering { TermId = fall, CourseGroupId = taught, Sections = [section] });
            db.TimetableVersions.Add(new TimetableVersion
            {
                Id = Guid.NewGuid(), TermId = fall, Name = "Sample data: start", Origin = VersionOrigin.CpSat, Status = VersionStatus.Published, CreatedAt = DateTimeOffset.UtcNow,
                Assignments = [new Assignment { Section = section, DayPatternId = (await db.DayPatterns.FirstAsync()).Id, StartSlot = 1, InstructorId = a }],
            });
            db.Eligibilities.Add(new Eligibility { InstructorId = a, CourseGroupId = ticked, Source = EligibilitySource.Ticked, TermId = fall });
            db.InstructorPreferences.Add(new InstructorPreference { InstructorId = a, TermId = fall, PreferredSlots = [5] });
            await db.SaveChangesAsync();
        }
        await AllowAsync(a, fall, allowed);

        // No Spring 2069/70: admin-allowed courses come from the latest earlier term, Fall 2070/71 (D-61).
        var spring = await CreateTermAsync("Spring", 2070);
        await AssertConflictAsync(await PrefillAsync(spring), "There is no Spring 2069/70 term");
        var expected = new (string, string, string?)[]
        {
            ("Sample Start1", "TaughtBefore", null), ("Sample Start2", "AllowedByAdmin", "Fall 2070/71"), ("Sample Start3", "Ticked", "Fall 2070/71"),
        };
        Assert.Equal(expected, await EligibleAsync(a, spring));
        Assert.Equal("CarriedOver", (await FormAnswerAsync(a, spring)).GetProperty("status").GetString());

        // Courses added by hand have their eligible instructors at once; the others are listed.
        foreach (var id in new[] { taught, allowed, ticked, nobody })
            await OkAsync(await Client.PostAsJsonAsync($"/api/offerings/{spring}", new { courseGroupId = id, sectionCount = 2 }), HttpStatusCode.Created);
        var listed = Assert.Single(await UncoveredAsync(spring));
        Assert.Equal((nobody, "Sample Start4", 2), (listed.GetProperty("courseGroupId").GetInt32(), listed.GetProperty("label").GetString(), listed.GetProperty("sectionCount").GetInt32()));
        await AllowAsync(a, spring, nobody);
        Assert.Empty(await WithoutInstructorsAsync(spring));
        await OkAsync(await Client.PostAsync($"/api/instructors/{a}/deactivate", null));               // can't teach any more
        Assert.Equal(new[] { taught, allowed, ticked, nobody }.Order(), (await WithoutInstructorsAsync(spring)).Order());
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync("/api/offerings/999999/without-instructors")).StatusCode);

        // In Summer only instructors available in Summer count (D-22).
        var b = await NewInstructorAsync("Sample data: Start B");
        var summer = await CreateTermAsync("Summer", 2070);
        await OkAsync(await Client.PostAsJsonAsync($"/api/offerings/{summer}", new { courseGroupId = late, sectionCount = 1 }), HttpStatusCode.Created);
        await AllowAsync(b, summer, late);
        Assert.Equal([late], await WithoutInstructorsAsync(summer));
        await OkAsync(await Client.PutAsJsonAsync($"/api/instructors/{b}", new { name = "Sample data: Start B", rank = "Lecturer", availableInSummer = true, isActive = true }));
        Assert.Empty(await WithoutInstructorsAsync(summer));
    }

    [DbFact]
    public async Task Prefill_after_creation_adds_only_the_missing_allowed_courses_of_its_source()
    {
        var a = await NewInstructorAsync("Sample data: Twice A");
        var c = await NewCoursesAsync("Twice", 4);
        var earlier = await CreateTermAsync("Spring", 2073);
        await AllowAsync(a, earlier, c[0]);
        var target = await CreateTermAsync("Fall", 2075);              // no Fall 2074/75 yet: the latest earlier term is used
        Assert.Equal([("Sample Twice1", "AllowedByAdmin", "Spring 2073/74")], await EligibleAsync(a, target));

        var source = await CreateTermAsync("Fall", 2074);
        await OkAsync(await Client.PostAsJsonAsync($"/api/offerings/{source}", new { courseGroupId = c[1], sectionCount = 1 }), HttpStatusCode.Created);
        foreach (var course in c[1..]) await AllowAsync(a, source, course);
        await AllowAsync(a, target, c[2]);                             // already added by hand in the new term …
        await AllowAsync(a, target, c[3]);
        await OkAsync(await RemoveEligibleAsync(a, target, c[3]));     // … and one removed there

        var start = (await OkAsync(await PrefillAsync(target))).GetProperty("start");
        Assert.Equal((1, 0, 0, 0, 1), (start.GetProperty("allowedByAdmin").GetInt32(), start.GetProperty("taughtBefore").GetInt32(),
            start.GetProperty("tickedCourses").GetInt32(), start.GetProperty("instructorsWithCarriedAnswers").GetInt32(), start.GetProperty("skippedRemoved").GetInt32()));
        Assert.Equal(new (string, string, string?)[]
            {
                ("Sample Twice1", "AllowedByAdmin", "Spring 2073/74"), ("Sample Twice2", "AllowedByAdmin", "Fall 2074/75"), ("Sample Twice3", "AllowedByAdmin", null),
            }, await EligibleAsync(a, target));
        Assert.Equal(1, (await RemovedCoursesAsync(a, target)).GetArrayLength());
    }

    [DbFact]
    public async Task Latest_choice_of_the_administrator_wins_in_a_new_term_whichever_term_it_was_made_in()
    {
        var a = await NewInstructorAsync("Sample data: Choice A");
        var c = await NewCoursesAsync("Choice", 3);
        var (removed, readded, elsewhere) = (c[0], c[1], c[2]);
        int fall = await CreateTermAsync("Fall", 2080);
        foreach (var course in new[] { removed, readded }) await AllowAsync(a, fall, course);
        var existing = await CreateTermAsync("Spring", 2080);          // created before the choices below

        // Remove, then new term. Remove, add again, then new term.
        await OkAsync(await RemoveEligibleAsync(a, fall, removed));
        await OkAsync(await RemoveEligibleAsync(a, fall, readded));
        await AllowAsync(a, fall, readded);
        await AllowAsync(a, existing, elsewhere);
        var next = await CreateTermAsync("Fall", 2081);
        // 'elsewhere' was allowed in Spring only and never removed: allowed courses come from the pre-fill term.
        Assert.Equal([("Sample Choice2", "AllowedByAdmin", "Fall 2080/81")], await EligibleAsync(a, next));
        var why = Assert.Single((await RemovedCoursesAsync(a, next)).EnumerateArray());
        Assert.Equal(("Sample Choice1", "Fall 2080/81", "test"),
            (why.GetProperty("label").GetString(), why.GetProperty("removedInTerm").GetString(), why.GetProperty("removedBy").GetString()));
        Assert.True(why.GetProperty("removedAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-10));

        // Terms that already exist don't change.
        Assert.Equal(["Sample Choice1", "Sample Choice2", "Sample Choice3"], (await EligibleAsync(a, existing)).Select(e => e.Label));
        Assert.Equal(0, (await RemovedCoursesAsync(a, existing)).GetArrayLength());

        // By time, not by term order: the later choices are made in the older terms, against what the newer term has.
        await AllowAsync(a, next, removed);                            // add it back where it was left out …
        Assert.Equal(0, (await RemovedCoursesAsync(a, next)).GetArrayLength());
        await OkAsync(await RemoveEligibleAsync(a, existing, readded)); // … and remove the other one in Spring
        var later = await CreateTermAsync("Fall", 2082);
        Assert.Equal([("Sample Choice1", "AllowedByAdmin", "Fall 2081/82")], await EligibleAsync(a, later));
        why = Assert.Single((await RemovedCoursesAsync(a, later)).EnumerateArray());
        Assert.Equal(("Sample Choice2", "Spring 2080/81"), (why.GetProperty("label").GetString(), why.GetProperty("removedInTerm").GetString()));
        await OkAsync(await PrefillAsync(next), HttpStatusCode.Conflict);   // Fall 2080/81 has no offering; nothing changes
        Assert.Equal(2, (await EligibleAsync(a, next)).Count);

        // Added back in Spring: the next term has it again, although the latest Fall has it removed.
        await AllowAsync(a, existing, readded);
        var last = await CreateTermAsync("Fall", 2083);
        Assert.Equal(new (string, string, string?)[]
            { ("Sample Choice1", "AllowedByAdmin", "Fall 2081/82"), ("Sample Choice2", "AllowedByAdmin", "Spring 2080/81") }, await EligibleAsync(a, last));
        Assert.Equal(0, (await RemovedCoursesAsync(a, last)).GetArrayLength());
    }

    [DbFact]
    public async Task Removed_ticked_and_taught_courses_are_not_brought_back_by_reimport()
    {
        Eligibility ticked, taught;
        string tickedName, taughtName;
        await using (var db = new TestDatabase().CreateContext())
        {
            var entries = await db.Eligibilities.AsNoTracking().Include(e => e.Instructor).Where(e => e.TermId == TermId).OrderBy(e => e.Id).ToListAsync();
            var single = entries.GroupBy(e => (e.InstructorId, e.CourseGroupId)).Where(g => g.Count() == 1).Select(g => g.Single()).ToList();
            ticked = single.First(e => e.Source == EligibilitySource.Ticked);
            taught = single.First(e => e.Source == EligibilitySource.TaughtBefore);
            (tickedName, taughtName) = (ticked.Instructor!.Name, taught.Instructor!.Name);
        }
        Eligibility[] both = [ticked, taught];
        try
        {
            foreach (var e in both) await OkAsync(await RemoveEligibleAsync(e.InstructorId, TermId, e.CourseGroupId));
            var report = await ReimportAsync();

            await using var db = new TestDatabase().CreateContext();
            foreach (var e in both)
                Assert.False(await db.Eligibilities.AnyAsync(x => x.InstructorId == e.InstructorId && x.CourseGroupId == e.CourseGroupId && x.TermId == TermId));
            var skipped = report.Issues.Where(i => i.Kind == RemovalRecords.SkippedKind).Select(i => i.Item).ToList();
            Assert.Contains(skipped, s => s.StartsWith($"{tickedName}: ticked "));
            Assert.Contains(skipped, s => s.StartsWith($"{taughtName}: taught before "));
        }
        finally
        {
            // Back to the imported state for the other tests.
            await using (var db = new TestDatabase().CreateContext())
                foreach (var e in both)
                {
                    await db.RemovedImportItems.Where(r => r.InstructorId == e.InstructorId && r.CourseGroupId == e.CourseGroupId && r.TermId == TermId).ExecuteDeleteAsync();
                    await db.EligibilityChoices.Where(c => c.InstructorId == e.InstructorId && c.CourseGroupId == e.CourseGroupId).ExecuteDeleteAsync();
                }
            await ReimportAsync();
        }
        Assert.Contains(await EligibleAsync(ticked.InstructorId, TermId), e => e.Source == "Ticked");
    }

    [DbFact]
    public async Task Summer_availability_starts_from_the_Summer_workbook_and_keeps_the_admins_value()
    {
        // Available exactly when the instructor taught in the imported Summer 2026 timetable (D-56).
        List<Instructor> all;
        HashSet<int> inSummer;
        await using (var db = new TestDatabase().CreateContext())
        {
            all = await db.Instructors.AsNoTracking().Where(i => i.SummerAvailabilitySource == SummerAvailabilitySource.Summer2026Workbook).ToListAsync();
            inSummer = (await db.Assignments.Where(x => x.InstructorId != null
                    && db.TimetableVersions.Any(v => v.Id == x.VersionId && db.Terms.Any(t => t.Id == v.TermId && t.Name == "Summer 2025/26")))
                .Select(x => x.InstructorId!.Value).Distinct().ToListAsync()).ToHashSet();
        }
        Assert.NotEmpty(inSummer);
        Assert.Contains(all, i => !i.AvailableInSummer);
        Assert.All(all, i => Assert.Equal(inSummer.Contains(i.Id), i.AvailableInSummer));

        // This instructor is only in the drop-down list (sheet Data), not in the timetable: not available.
        using (var wb = new XLWorkbook(SourceData.Workbook("Summer2026-2.xlsx")))
        {
            Assert.Contains(wb.Worksheet("Data").CellsUsed(), x => x.CachedValue.ToString() == PrivateNames.Aliased);
            Assert.DoesNotContain(wb.Worksheet("Main").CellsUsed(), x => x.CachedValue.ToString() == PrivateNames.Aliased || x.CachedValue.ToString() == PrivateNames.AliasSpelling);
        }
        Assert.False(all.Single(i => i.Name == PrivateNames.Aliased).AvailableInSummer);

        // A value set on the screen is marked and survives a re-import; saving without a change keeps the source.
        var person = all.First(i => i.AvailableInSummer);
        object Body(bool available) => new { name = person.Name, rank = person.Rank.ToString(), availableInSummer = available, isActive = person.IsActive };
        var url = $"/api/instructors/{person.Id}";
        Assert.Equal("Summer2026Workbook", (await OkAsync(await Client.PutAsJsonAsync(url, Body(true)))).GetProperty("summerAvailabilitySource").GetString());
        Assert.Equal("SetByAdmin", (await OkAsync(await Client.PutAsJsonAsync(url, Body(false)))).GetProperty("summerAvailabilitySource").GetString());

        // New on the screen without a value: not available, and the next import fills in the source.
        var added = await OkAsync(await Client.PostAsJsonAsync("/api/instructors", new { name = "Sample data: Summer", rank = "Lecturer" }), HttpStatusCode.Created);
        Assert.False(added.GetProperty("availableInSummer").GetBoolean());
        Assert.Equal(JsonValueKind.Null, added.GetProperty("summerAvailabilitySource").ValueKind);

        var report = await ReimportAsync();
        var kept = await Client.GetFromJsonAsync<JsonElement>(url);
        Assert.False(kept.GetProperty("availableInSummer").GetBoolean());
        Assert.Equal("SetByAdmin", kept.GetProperty("summerAvailabilitySource").GetString());
        var filled = await Client.GetFromJsonAsync<JsonElement>($"/api/instructors/{added.GetProperty("id").GetInt32()}");
        Assert.Equal("Summer2026Workbook", filled.GetProperty("summerAvailabilitySource").GetString());
        Assert.False(filled.GetProperty("availableInSummer").GetBoolean());

        // Names in the workbook that match nobody are listed, never guessed.
        var unmatched = report.Issues.Where(i => i.Kind == SummerAvailabilityImporter.UnmatchedKind).ToList();
        Assert.All(report.Issues.Where(i => i.Kind == "Instructor not in the current list" && i.Source!.StartsWith("Summer2026")),
            i => Assert.Contains(unmatched, u => u.Item == i.Item));
        await using var restore = new TestDatabase().CreateContext();
        await restore.Instructors.Where(i => i.Id == person.Id).ExecuteUpdateAsync(s => s
            .SetProperty(i => i.AvailableInSummer, true).SetProperty(i => i.SummerAvailabilitySource, SummerAvailabilitySource.Summer2026Workbook));
    }

    [DbTheory]
    [InlineData("Sample A/B 1")]
    [InlineData("Sample A%2FB 1")]
    [InlineData("د. عينة / Sample+?#")]
    public async Task Aliases_with_special_characters_can_be_removed(string alias)
    {
        var instructor = await NewInstructorAsync($"Sample data: Slash {Guid.NewGuid():N}");
        var hall = (await HallAsync("IJC-01")).GetProperty("id").GetInt32();
        // On Kestrel, because the in-memory test server has no raw URL, which the fix needs.
        await using var kestrel = new TestApiFactory();
        kestrel.UseKestrel(0);
        kestrel.StartServer();
        var client = kestrel.CreateClient();
        foreach (var url in new[] { $"/api/instructors/{instructor}/aliases", $"/api/halls/{hall}/aliases" })
        {
            string?[] Aliases(JsonElement e) => e.GetProperty("aliases").EnumerateArray().Select(x => x.GetString()).ToArray();
            Assert.Contains(alias, Aliases(await OkAsync(await client.PostAsJsonAsync(url, new { alias }))));
            Assert.DoesNotContain(alias, Aliases(await OkAsync(await client.DeleteAsync($"{url}/{Uri.EscapeDataString(alias)}"))));
        }
    }
}

/// <summary>A theory that needs PostgreSQL; see <see cref="DbFactAttribute"/>.</summary>
public sealed class DbTheoryAttribute : TheoryAttribute
{
    public DbTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(TestDatabase.ConnectionString)) Skip = "Set HTU_TEST_DB to run database tests.";
    }
}
