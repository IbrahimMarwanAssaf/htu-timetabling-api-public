using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Import.Placeholders;
using Timetabling.Infrastructure.Solving;
using Eligibility = Timetabling.Domain.Entities.Eligibility;

namespace Timetabling.Api.Tests;

/// <summary>
/// D-79 (HC-029, D-09, D-06): the term copy with the study plans' other-school courses and their estimated number of
/// sections. Invented SCI courses and counts (sample data), real plan structure: FoC in Y1-S1 of the 2026 plan, shared
/// and program-only courses in Y2-S1 and Y3-S1 of the 2022 plan.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class PlaceholderEstimateTests(TestDatabase database) : IAsyncLifetime
{
    private const string Source = "Fall 2026/27";
    private const string Target = "Fall 2026/27 with other schools (estimate)";
    private TestApiFactory? factory;
    private int sourceId;

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(TestDatabase.ConnectionString)) return;
        await database.ResetAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        factory = new TestApiFactory();

        await using var db = database.CreateContext();
        var term = new Term { Name = Source, Kind = TermKind.Fall, AcademicYearStart = 2026 };
        var instructor = new Instructor { Name = "Sample instructor", Rank = Rank.AssistantProfessor };
        CourseGroup G(string label) => new() { Label = label, Title = $"Sample {label}", SectionLimit = 24 };
        var (foc, sdlc, security, dsProg, crp, os) = (G("FoC"), G("SDLC"), G("Security"), G("DS Prog."), G("CRP"), G("OS"));
        db.AddRange(term, instructor, foc, sdlc, security, dsProg, crp, os);
        await db.SaveChangesAsync();

        void Plan(CourseGroup g, PlanVersion plan, string semester, params StudyProgram[] programs)
        {
            foreach (var p in programs)
                db.Add(new PlanCourse { CourseGroupId = g.Id, Plan = plan, Program = p, Semester = semester, YearLevel = semester[1] - '0' });
        }
        var all = new[] { StudyProgram.CS, StudyProgram.CYS, StudyProgram.DSAI };
        Plan(foc, PlanVersion.Plan2026, "Y1-S1", all);
        Plan(foc, PlanVersion.Plan2022, "Y1-S1", all);   // year 1 of the 2022 plan is not taught in Fall 2026/27 (D-12)
        Plan(sdlc, PlanVersion.Plan2022, "Y2-S1", StudyProgram.CS, StudyProgram.CYS);
        Plan(security, PlanVersion.Plan2022, "Y2-S1", all);
        Plan(dsProg, PlanVersion.Plan2022, "Y2-S1", StudyProgram.DSAI);
        Plan(crp, PlanVersion.Plan2022, "Y3-S1", all);
        Plan(os, PlanVersion.Plan2022, "Y3-S1", StudyProgram.CYS);
        foreach (var (g, n) in new[] { (foc, 6), (sdlc, 3), (security, 2), (dsProg, 1), (crp, 4), (os, 5) })
            db.Add(new Offering { TermId = term.Id, CourseGroupId = g.Id, Sections = Enumerable.Range(1, n).Select(i => new Section { Number = i, PlanningSize = 20 + i }).ToList() });
        db.Add(new InstructorPreference { InstructorId = instructor.Id, TermId = term.Id, PreferredSlots = [2, 3], OkWithSaturday = false });
        db.Add(new InstructorUnavailability { InstructorId = instructor.Id, TermId = term.Id, Day = TeachingDays.Sun, SlotIndex = 1, Approved = true });
        db.Add(new Eligibility { InstructorId = instructor.Id, CourseGroupId = foc.Id, Source = EligibilitySource.Ticked, TermId = term.Id });
        await db.SaveChangesAsync();

        var focSection = await db.Sections.Where(s => s.OfferingId == db.Offerings.Single(o => o.CourseGroupId == foc.Id).Id && s.Number == 2).SingleAsync();
        db.Add(new TimetableVersion
        {
            Id = Guid.NewGuid(), TermId = term.Id, Name = "Imported draft", Origin = VersionOrigin.Import, CreatedAt = DateTimeOffset.UtcNow,
            Assignments = [new Assignment { SectionId = focSection.Id, DayPatternId = 1, StartSlot = 3, HallId = await db.Halls.Select(h => h.Id).FirstAsync(), InstructorId = instructor.Id, LockTime = true }],
        });
        await db.SaveChangesAsync();
        sourceId = term.Id;
    }

    public async Task DisposeAsync()
    {
        if (factory is null) return;
        await factory.DisposeAsync();
        await database.ResetAsync();
    }

    private async Task<(int Code, string Text)> RunAsync(params string[] args)
    {
        var output = new StringWriter();
        return (await PlaceholderEstimateCommand.RunAsync(factory!.Services, args, output), output.ToString());
    }

    /// <summary>Everything of the source term and the shared courses, to prove that the command never writes to it.</summary>
    private async Task<string> SourceStateAsync()
    {
        await using var db = database.CreateContext();
        return JsonSerializer.Serialize(new
        {
            term = await db.Terms.AsNoTracking().SingleAsync(t => t.Id == sourceId),
            offerings = await db.Offerings.AsNoTracking().Where(o => o.TermId == sourceId).OrderBy(o => o.Id)
                .Select(o => new { o.Id, o.CourseGroupId, Sections = o.Sections.OrderBy(s => s.Id).Select(s => new { s.Id, s.Number, s.PlanningSize, s.CapacityOverride }) }).ToListAsync(),
            prefs = await db.InstructorPreferences.AsNoTracking().Where(p => p.TermId == sourceId).OrderBy(p => p.Id).Select(p => new { p.Id, p.PreferredSlots, p.OkWithSaturday }).ToListAsync(),
            eligibility = await db.Eligibilities.AsNoTracking().Where(e => e.TermId == sourceId).OrderBy(e => e.Id).Select(e => new { e.Id, e.CourseGroupId }).ToListAsync(),
            versions = await db.TimetableVersions.AsNoTracking().Where(v => v.TermId == sourceId).OrderBy(v => v.Id)
                .Select(v => new { v.Id, v.Name, v.Status, Assignments = v.Assignments.OrderBy(a => a.Id).Select(a => new { a.Id, a.SectionId, a.DayPatternId, a.StartSlot, a.HallId, a.InstructorId, a.LockTime }) }).ToListAsync(),
            groups = await db.CourseGroups.AsNoTracking().Where(g => !g.IsPlaceholder).OrderBy(g => g.Id).Select(g => new { g.Id, g.Label, g.Title }).ToListAsync(),
        });
    }

    [DbFact]
    public async Task Estimate_FollowsTheD79Rule()
    {
        await using var db = database.CreateContext();
        var term = await db.Terms.SingleAsync(t => t.Id == sourceId);
        var estimates = (await new PlaceholderEstimator(db).EstimateAsync(term, PlaceholderEstimator.Fall2026)).ToDictionary(e => e.Course.Label);

        Assert.All(estimates.Values, e => Assert.Null(e.Problem));
        // Y1-S1 (2026 plan): shared with FoC, so FoC's count, not 3 × 6.
        foreach (var label in new[] { "Eng. Pre-Int. (est.)", "Military Sc. (est.)", "Arabic (est.)", "Prof. Skills (est.)", "Func. Maths (est.)", "STEM Lab 1 (est.)" })
            Assert.Equal(6, estimates[label].Sections);
        // Y2-S1 (2022 plan): CS and CYS take SDLC 3, DSAI Security 2; SDLC is counted once (spec v1.31): 3 + 2.
        Assert.Equal(5, estimates["Eng. Upper-Int. (est.)"].Sections);
        Assert.Contains("DSAI: largest Security = 2", estimates["Eng. Upper-Int. (est.)"].Steps);
        // Y3-S1 (2022 plan): CS CRP 4, CYS OS 5, DSAI CRP 4; CRP once: 4 + 5.
        Assert.Equal(9, estimates["Bootcamp (est.)"].Sections);
        Assert.True(estimates["Bootcamp (est.)"].Course.Bootcamp);
    }

    [DbFact]
    public async Task Command_CopiesTheTermAndAddsTheEstimate_SourceUnchanged()
    {
        var before = await SourceStateAsync();
        var (code, text) = await RunAsync();
        Assert.True(code == 0, text);
        Assert.Equal(before, await SourceStateAsync());

        await using var db = database.CreateContext();
        var target = await db.Terms.SingleAsync(t => t.Name == Target);
        Assert.Equal((TermKind.Fall, 2026), (target.Kind, target.AcademicYearStart));

        // The SCI offering is copied section by section.
        var offerings = await db.Offerings.AsNoTracking().Include(o => o.CourseGroup).Include(o => o.Sections).Where(o => o.TermId == target.Id).ToListAsync();
        var sci = offerings.Where(o => !o.CourseGroup!.IsPlaceholder).ToDictionary(o => o.CourseGroup!.Label, o => o.Sections.OrderBy(s => s.Number).Select(s => s.PlanningSize).ToList());
        Assert.Equal([21, 22, 23, 24, 25, 26], sci["FoC"]);
        Assert.Equal(6, sci.Count);
        Assert.Equal(1, await db.InstructorPreferences.CountAsync(p => p.TermId == target.Id && !p.OkWithSaturday));
        Assert.Equal(1, await db.InstructorUnavailabilities.CountAsync(u => u.TermId == target.Id && u.Approved));
        Assert.Equal(1, await db.Eligibilities.CountAsync(e => e.TermId == target.Id));

        // The placeholders: 8 courses, proposed times (no event row), labelled, in the right clash groups.
        var placeholders = offerings.Where(o => o.CourseGroup!.IsPlaceholder).ToDictionary(o => o.CourseGroup!.Label);
        Assert.Equal(8, placeholders.Count);
        Assert.All(placeholders.Values, o => Assert.StartsWith(PlaceholderEstimator.Mark, o.CourseGroup!.Title));
        Assert.Equal(6, placeholders["Arabic (est.)"].Sections.Count);
        Assert.Equal(5, placeholders["Eng. Upper-Int. (est.)"].Sections.Count);
        Assert.Equal(9, placeholders["Bootcamp (est.)"].Sections.Count);
        Assert.True(placeholders["Bootcamp (est.)"].CourseGroup!.IsBootcamp);
        Assert.Equal(2, placeholders["Bootcamp (est.)"].CourseGroup!.MeetingSlots);
        Assert.All(placeholders.Values.Where(o => !o.CourseGroup!.IsBootcamp), o => Assert.Equal(1, o.CourseGroup!.MeetingSlots));
        Assert.False(await db.PlaceholderEvents.AnyAsync());
        var clash = await db.ClashGroups.AsNoTracking().Include(c => c.Courses).ToDictionaryAsync(c => c.Name, c => c.Courses.Select(g => g.Label).ToHashSet());
        foreach (var p in new[] { "CS", "CYS", "DSAI" })
        {
            Assert.Contains("STEM Lab 1 (est.)", clash[$"2026-{p}-Y1"]);
            Assert.Contains("Eng. Upper-Int. (est.)", clash[$"2022-{p}-Y2"]);
            Assert.Contains("Bootcamp (est.)", clash[$"2022-{p}-Y3"]);
        }
        // Not offered in the source term.
        Assert.False(await db.Offerings.AnyAsync(o => o.TermId == sourceId && o.CourseGroup!.IsPlaceholder));

        // The imported draft is copied onto the new sections, as a Draft, with its lock.
        var draft = await db.TimetableVersions.AsNoTracking().Include(v => v.Assignments).ThenInclude(a => a.Section).SingleAsync(v => v.TermId == target.Id);
        Assert.Equal((VersionOrigin.Import, VersionStatus.Draft), (draft.Origin, draft.Status));
        var a = Assert.Single(draft.Assignments);
        Assert.Equal((2, 3, true), (a.Section!.Number, a.StartSlot, a.LockTime));
        Assert.Equal(sci.Count + placeholders.Count, offerings.Count);
        Assert.Contains(offerings, o => o.Sections.Any(s => s.Id == a.SectionId) && o.CourseGroup!.Label == "FoC");

        // The solvers see the placeholders with times to propose.
        var inst = await new ProblemInstanceBuilder(db).BuildAsync(target.Id);
        var courses = inst.Courses.ToDictionary(c => c.Id);
        var phSections = inst.Sections.Where(s => courses[s.CourseId].IsPlaceholder).ToList();
        Assert.Equal(6 * 6 + 5 + 9, phSections.Count);
        Assert.All(phSections, s => Assert.Null(s.AgreedTime));
        Assert.Contains("Bootcamp (est.)", text);
    }

    [DbFact]
    public async Task Command_Rebuild_ReplacesOnlyTheCopy()
    {
        Assert.Equal(0, (await RunAsync()).Code);
        int oldId;
        await using (var db = database.CreateContext())
        {
            oldId = await db.Terms.Where(t => t.Name == Target).Select(t => t.Id).SingleAsync();
            // Something only the copy has: a run and a version of its own.
            var run = new Run { Id = Guid.NewGuid(), TermId = oldId, Engine = RunEngine.CpSat, TimeLimitSeconds = 10, Workers = 1, Status = RunStatus.Completed, CreatedAt = DateTimeOffset.UtcNow };
            db.Add(run);
            db.Add(new TimetableVersion { Id = Guid.NewGuid(), TermId = oldId, Name = "Copy run", Origin = VersionOrigin.CpSat, CreatedAt = DateTimeOffset.UtcNow, RunId = run.Id });
            // The source changes: SDLC loses a section, so the estimate becomes 2 + 2.
            await db.Sections.Where(s => s.OfferingId == db.Offerings.Single(o => o.TermId == sourceId && o.CourseGroup!.Label == "SDLC").Id && s.Number == 3).ExecuteDeleteAsync();
            await db.SaveChangesAsync();
        }
        var before = await SourceStateAsync();
        var (code, text) = await RunAsync("--rebuild");
        Assert.True(code == 0, text);
        Assert.Contains("Deleted the earlier copy", text);
        Assert.Equal(before, await SourceStateAsync());

        await using var check = database.CreateContext();
        var target = await check.Terms.SingleAsync(t => t.Name == Target);
        Assert.NotEqual(oldId, target.Id);
        Assert.Equal(2, await check.Terms.CountAsync());
        Assert.False(await check.Runs.AnyAsync(r => r.TermId == oldId));
        Assert.False(await check.TimetableVersions.AnyAsync(v => v.TermId == oldId));
        Assert.False(await check.Offerings.AnyAsync(o => o.TermId == oldId));
        Assert.False(await check.InstructorPreferences.AnyAsync(p => p.TermId == oldId));
        Assert.False(await check.Eligibilities.AnyAsync(e => e.TermId == oldId));
        Assert.Equal(4, await check.Sections.CountAsync(s => check.Offerings.Any(o => o.Id == s.OfferingId && o.TermId == target.Id && o.CourseGroup!.Label == "Eng. Upper-Int. (est.)")));
        Assert.Equal(8, await check.CourseGroups.CountAsync(g => g.IsPlaceholder));   // the courses are reused, not doubled
        Assert.Single(await check.TimetableVersions.Where(v => v.TermId == target.Id).ToListAsync());
    }

    [DbFact]
    public async Task Command_RunAgain_ChangesNothing()
    {
        Assert.Equal(0, (await RunAsync()).Code);
        await using var db = database.CreateContext();
        var sections = await db.Sections.CountAsync();
        var (code, text) = await RunAsync();
        Assert.True(code == 0, text);
        Assert.Contains("exists already", text);
        Assert.Equal(sections, await db.Sections.CountAsync());
        Assert.Equal(1, await db.Terms.CountAsync(t => t.Name == Target));
    }

    [DbFact]
    public async Task Command_CaseNotCovered_WritesNothing()
    {
        await using (var db = database.CreateContext())
            await db.PlanCourses.Where(p => p.Program == StudyProgram.DSAI && p.Semester == "Y2-S1").ExecuteDeleteAsync();
        var before = await SourceStateAsync();
        var (code, text) = await RunAsync();
        Assert.Equal(2, code);
        Assert.Contains("D-79 doesn't cover this", text);
        Assert.Equal(before, await SourceStateAsync());
        await using var check = database.CreateContext();
        Assert.False(await check.Terms.AnyAsync(t => t.Name == Target));
        Assert.False(await check.CourseGroups.AnyAsync(g => g.IsPlaceholder));
    }

    [DbFact]
    public async Task Command_DryRunAndBadArguments_WriteNothing()
    {
        var before = await SourceStateAsync();
        var dry = await RunAsync("--dry-run");
        Assert.Equal(0, dry.Code);
        Assert.Contains("9 sections", dry.Text);
        Assert.Equal(2, (await RunAsync(Source, Source)).Code);
        Assert.Equal(2, (await RunAsync("No such term")).Code);
        Assert.Equal(2, (await RunAsync("--replace")).Code);
        Assert.Equal(before, await SourceStateAsync());
        await using var db = database.CreateContext();
        Assert.Equal(1, await db.Terms.CountAsync());
    }

    [DbFact]
    public async Task Command_RefusesATermWhosePlanSemestersDiffer()
    {
        await using (var db = database.CreateContext())
        {
            db.Add(new Term { Name = "Spring 2026/27", Kind = TermKind.Spring, AcademicYearStart = 2026 });
            await db.SaveChangesAsync();
        }
        var (code, text) = await RunAsync("Spring 2026/27", "Spring copy");
        Assert.Equal(2, code);
        Assert.Contains("not taught", text);
    }

    // ---- D-85: the estimated courses in a new term

    private async Task<JsonElement> SendAsync(HttpMethod method, string url, HttpStatusCode expected = HttpStatusCode.OK, object? body = null)
    {
        var response = await factory!.CreateClient().SendAsync(new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<JsonElement>(text);
    }

    private async Task<int> NewTermAsync(string kind, int year) =>
        (await SendAsync(HttpMethod.Post, "/api/terms", HttpStatusCode.Created, new { kind, academicYearStart = year })).GetProperty("id").GetInt32();

    private static string[] Labels(JsonElement list) => list.EnumerateArray().Select(c => c.GetProperty("label").GetString()!).ToArray();

    private async Task<Dictionary<string, int>> OfferedAsync(int termId)
    {
        await using var db = database.CreateContext();
        return await db.Offerings.Where(o => o.TermId == termId && o.CourseGroup!.IsPlaceholder)
            .Select(o => new { o.CourseGroup!.Label, o.Sections.Count }).ToDictionaryAsync(o => o.Label, o => o.Count);
    }

    [DbFact]
    public async Task Prefill_IncludesTheEstimateOnlyWhenAsked()
    {
        Assert.Equal(0, (await RunAsync()).Code);
        var id = await NewTermAsync("Fall", 2027);

        // Fall 2027/28: year 2 follows the 2026 plan (D-12), so the 2022 plan's year-2 course is left out, with the reason.
        var offer = await SendAsync(HttpMethod.Get, $"/api/terms/{id}/other-school-courses");
        Assert.True(offer.GetProperty("available").GetBoolean());
        Assert.Equal(Target, offer.GetProperty("sourceTermName").GetString());
        Assert.Equal(7, Labels(offer.GetProperty("courses")).Length);
        Assert.Equal(6 * 6 + 9, offer.GetProperty("sectionCount").GetInt32());
        var left = Assert.Single(offer.GetProperty("leftOut").EnumerateArray());
        Assert.Equal("Eng. Upper-Int. (est.)", left.GetProperty("label").GetString());
        Assert.Equal("It belongs to year 2 of the 2022 study plan, which is not taught in Fall 2027/28.", left.GetProperty("reason").GetString());
        Assert.Empty(await OfferedAsync(id));                       // asking changes nothing

        var result = await SendAsync(HttpMethod.Post, $"/api/terms/{id}/prefill-offering?includeOtherSchools=true");
        Assert.Equal(Source, result.GetProperty("sourceTerm").GetProperty("name").GetString());
        Assert.Equal(6 + 7, result.GetProperty("courseGroupCount").GetInt32());
        Assert.Equal(21 + 45, result.GetProperty("sectionCount").GetInt32());
        Assert.Equal(7, Labels(result.GetProperty("otherSchools").GetProperty("courses")).Length);
        var offered = await OfferedAsync(id);
        Assert.Equal((7, 6, 9), (offered.Count, offered["Arabic (est.)"], offered["Bootcamp (est.)"]));
        await using (var db = database.CreateContext())
        {
            Assert.False(await db.PlaceholderEvents.AnyAsync());    // D-09 b: the system proposes the times
            var inst = await new ProblemInstanceBuilder(db).BuildAsync(id);
            Assert.Equal(45, inst.Sections.Count(s => inst.Courses.Single(c => c.Id == s.CourseId).IsPlaceholder && s.AgreedTime is null));
        }
        await SendAsync(HttpMethod.Post, $"/api/terms/{id}/prefill-offering?includeOtherSchools=true", HttpStatusCode.Conflict);

        // Without the option none is copied, also when last year's own term has them.
        var next = await NewTermAsync("Fall", 2028);
        var plain = await SendAsync(HttpMethod.Post, $"/api/terms/{next}/prefill-offering");
        Assert.Equal(6, plain.GetProperty("courseGroupCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, plain.GetProperty("otherSchools").ValueKind);
        Assert.Empty(await OfferedAsync(next));
    }

    [DbFact]
    public async Task Prefill_LeavesOutWhatIsOfferedOrEnteredByTheOtherSchool()
    {
        Assert.Equal(0, (await RunAsync()).Code);
        var id = await NewTermAsync("Fall", 2027);
        await using (var db = database.CreateContext())
        {
            // Real data for Arabic (same course code) and an estimated course added by hand.
            db.Add(new Offering
            {
                TermId = id, Sections = [new Section { Number = 1 }],
                CourseGroup = new CourseGroup { Label = "Arabic", Title = "Arabic", IsPlaceholder = true, MeetingSlots = 1, SectionLimit = 24, Codes = [new CourseCode { Code = "30301111" }] },
            });
            db.Add(new Offering { TermId = id, CourseGroupId = await db.CourseGroups.Where(g => g.Label == "Bootcamp (est.)").Select(g => g.Id).SingleAsync(), Sections = [new Section { Number = 1 }] });
            await db.SaveChangesAsync();
        }
        var result = (await SendAsync(HttpMethod.Post, $"/api/terms/{id}/prefill-offering?includeOtherSchools=true")).GetProperty("otherSchools");
        var reasons = result.GetProperty("leftOut").EnumerateArray().ToDictionary(c => c.GetProperty("label").GetString()!, c => c.GetProperty("reason").GetString()!);
        Assert.Equal(3, reasons.Count);
        Assert.Contains("own data", reasons["Arabic (est.)"]);
        Assert.Contains("already offers it", reasons["Bootcamp (est.)"]);
        var offered = await OfferedAsync(id);
        Assert.Equal((1, 1, false), (offered["Arabic"], offered["Bootcamp (est.)"], offered.ContainsKey("Arabic (est.)")));
    }

    [DbFact]
    public async Task Prefill_WithoutAnEstimate_SaysWhyAndCopiesNothing()
    {
        var id = await NewTermAsync("Fall", 2027);                  // the estimate was never made
        var offer = await SendAsync(HttpMethod.Get, $"/api/terms/{id}/other-school-courses");
        Assert.False(offer.GetProperty("available").GetBoolean());
        Assert.Contains("No Fall 2026/27 term", offer.GetProperty("reason").GetString());
        await SendAsync(HttpMethod.Post, $"/api/terms/{id}/prefill-offering?includeOtherSchools=true", HttpStatusCode.Conflict);
        await using (var db = database.CreateContext()) Assert.False(await db.Offerings.AnyAsync(o => o.TermId == id));

        var spring = await SendAsync(HttpMethod.Get, $"/api/terms/{await NewTermAsync("Spring", 2027)}/other-school-courses");
        Assert.Contains("only estimated for Fall", spring.GetProperty("reason").GetString());
        await SendAsync(HttpMethod.Get, "/api/terms/999999/other-school-courses", HttpStatusCode.NotFound);
    }
}
