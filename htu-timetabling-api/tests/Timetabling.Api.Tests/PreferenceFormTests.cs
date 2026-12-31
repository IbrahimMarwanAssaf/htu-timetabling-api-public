using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Identity;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Import.Form;
using Timetabling.Infrastructure.Import.Reference;
using Timetabling.Infrastructure.Solving;

namespace Timetabling.Api.Tests;

/// <summary>
/// The instructor form (FR-048, D-25, D-29, D-55, D-83) through the real login, on sample data: an instructor reaches only
/// their own form and only until the deadline, a new form replaces the old answers, and an unavailable time has no effect
/// until the administrator approves it (HC-006). Each test starts from an empty database; the class empties it at the end.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class PreferenceFormTests(TestDatabase database) : IAsyncLifetime
{
    private static readonly string TestPassword = $"Aa1!{Guid.NewGuid():N}";   // made up for each run
    private WebApplicationFactory<Program>? factory;
    private int earlier, term, one, two;                                       // term and instructor IDs
    private int offered, removed, taught, allowed, unticked, notTimetabled, placeholder, notOffered;   // course group IDs
    private Guid versionId;
    private TeachingDays day;                                                  // a day on which instructor one teaches in slot 1

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (factory is null) return;
        await factory.DisposeAsync();
        await database.ResetAsync();
    }

    private string FormUrl => $"/api/my/preference-forms/{term}";
    private string DeadlineUrl => $"/api/terms/{term}/preference-form";
    private string AnswersUrl => $"/api/terms/{term}/preference-answers";
    private string DecisionUrl(int instructor) => $"{AnswersUrl}/{instructor}/unavailable-times/decision";

    // ---------- The deadline ----------

    [DbFact]
    public async Task The_administrator_opens_moves_and_closes_the_form()
    {
        await StartAsync(open: false);
        var (admin, dean, me) = (await SignInAsync("admin"), await SignInAsync("dean"), await SignInAsync("one"));
        foreach (var client in new[] { admin, dean, me })
        {
            var closed = await OkAsync(await client.GetAsync(DeadlineUrl));
            Assert.Equal(JsonValueKind.Null, closed.GetProperty("deadline").ValueKind);
            Assert.False(closed.GetProperty("isOpen").GetBoolean());
        }
        Assert.Empty((await OkAsync(await me.GetAsync("/api/my/preference-forms"))).EnumerateArray());
        await ProblemAsync(await me.GetAsync(FormUrl), HttpStatusCode.NotFound);
        await ProblemAsync(await me.PutAsJsonAsync(FormUrl, Answers()), HttpStatusCode.Conflict);

        // D-83: the term has a stored version, whose A3 and A4 follow the answers, so opening asks first.
        var deadline = DateTimeOffset.UtcNow.AddDays(3).ToOffset(TimeSpan.FromHours(3));
        var ask = await ProblemAsync(await admin.PutAsJsonAsync(DeadlineUrl, new { deadline = deadline.ToString("O") }), HttpStatusCode.Conflict);
        Assert.Equal(versionId, Assert.Single(ask.GetProperty("affectedVersions").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.False((await OkAsync(await admin.GetAsync(DeadlineUrl))).GetProperty("isOpen").GetBoolean());

        var opened = await OkAsync(await admin.PutAsJsonAsync(DeadlineUrl, new { deadline = deadline.ToString("O"), confirm = true }));
        Assert.True(opened.GetProperty("isOpen").GetBoolean());
        Assert.Equal(deadline.UtcDateTime, opened.GetProperty("deadline").GetDateTimeOffset().UtcDateTime, TimeSpan.FromMilliseconds(1));
        var listed = Assert.Single((await OkAsync(await me.GetAsync("/api/my/preference-forms"))).EnumerateArray());
        Assert.Equal(term, listed.GetProperty("termId").GetInt32());
        Assert.True(listed.GetProperty("isOpen").GetBoolean());
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("submittedAt").ValueKind);

        // Moving an open form's deadline needs no confirmation; wrong values change nothing.
        await OkAsync(await admin.PutAsJsonAsync(DeadlineUrl, new { deadline = deadline.AddDays(1).ToString("O") }));
        foreach (var body in new object[]
                 {
                     new { },                                                                       // a missing field doesn't close the form
                     new { deadline = "2099-12-24T16:00:00" }, new { deadline = "2099-12-24" }, new { deadline = "soon" },   // no offset
                     new { deadline = "2020-01-01T00:00:00Z" }, new { deadline = "2099-13-45T16:00:00Z" },
                 })
            await ProblemAsync(await admin.PutAsJsonAsync(DeadlineUrl, body), HttpStatusCode.BadRequest);
        Assert.True((await OkAsync(await admin.GetAsync(DeadlineUrl))).GetProperty("isOpen").GetBoolean());

        await OkAsync(await admin.PutAsJsonAsync(DeadlineUrl, new { deadline = (string?)null }));
        await ProblemAsync(await me.PutAsJsonAsync(FormUrl, Answers()), HttpStatusCode.Conflict);
        await ProblemAsync(await admin.PutAsJsonAsync("/api/terms/999999/preference-form", new { deadline = (string?)null }), HttpStatusCode.NotFound);
    }

    [DbFact]
    public async Task After_the_deadline_the_form_can_be_read_but_not_changed()
    {
        await StartAsync();
        var me = await SignInAsync("one");
        await OkAsync(await me.PutAsJsonAsync(FormUrl, Answers(slots: [2])));
        await OkAsync(await me.PutAsJsonAsync(FormUrl, Answers(slots: [3])));   // editable until the deadline (D-29)
        await using (var db = database.CreateContext())
            await db.Terms.Where(t => t.Id == term).ExecuteUpdateAsync(s => s.SetProperty(t => t.PreferenceDeadline, DateTimeOffset.UtcNow.AddSeconds(-1)));

        var late = await ProblemAsync(await me.PutAsJsonAsync(FormUrl, Answers(slots: [4], times: [(TeachingDays.Mon, 1)])), HttpStatusCode.Conflict);
        Assert.Contains("deadline", late.GetProperty("detail").GetString());
        var form = await OkAsync(await me.GetAsync(FormUrl));
        Assert.False(form.GetProperty("isOpen").GetBoolean());
        Assert.Equal([3], form.GetProperty("preferredSlots").EnumerateArray().Select(s => s.GetInt32()));
        Assert.Empty(form.GetProperty("unavailableTimes").EnumerateArray());
        Assert.False((await OkAsync(await me.GetAsync("/api/my/preference-forms")))[0].GetProperty("isOpen").GetBoolean());
    }

    // ---------- The instructor's answers ----------

    [DbFact]
    public async Task A_new_form_replaces_carried_over_answers_and_keeps_other_eligible_courses()
    {
        await StartAsync();
        var (admin, me) = (await SignInAsync("admin"), await SignInAsync("one"));

        var before = await OkAsync(await me.GetAsync(FormUrl));
        Assert.Equal("Sample earlier term", before.GetProperty("carriedFromTerm").GetString());
        Assert.Equal(JsonValueKind.Null, before.GetProperty("submittedAt").ValueKind);
        // Only timetabled SCI courses offered in the term; the carried-over tick is shown, the removed course is marked.
        Assert.Equal(new[] { offered, removed, taught, allowed, unticked }.Order(), Courses(before).Keys.Order());
        Assert.Equal([offered], Courses(before).Where(c => c.Value.Ticked).Select(c => c.Key));
        Assert.Equal([removed], Courses(before).Where(c => c.Value.Removed).Select(c => c.Key));
        Assert.Equal("CarriedOver", (await AnswerAsync(admin, one)).GetProperty("status").GetString());
        Assert.Equal("None", (await AnswerAsync(admin, two)).GetProperty("status").GetString());

        var after = await OkAsync(await me.PutAsJsonAsync(FormUrl,
            Answers([unticked, removed, unticked], [5, 2, 5], saturday: false, "Course", [(TeachingDays.Wed, 2), (TeachingDays.Sat, 1), (TeachingDays.Wed, 2)])));
        Assert.Equal(JsonValueKind.Null, after.GetProperty("carriedFromTerm").ValueKind);
        Assert.Equal(JsonValueKind.String, after.GetProperty("submittedAt").ValueKind);
        Assert.Equal(new[] { removed, unticked }.Order(), Courses(after).Where(c => c.Value.Ticked).Select(c => c.Key).Order());
        Assert.Equal([2, 5], after.GetProperty("preferredSlots").EnumerateArray().Select(s => s.GetInt32()));
        Assert.False(after.GetProperty("okWithSaturday").GetBoolean());
        Assert.Equal("Course", after.GetProperty("priority").GetString());
        Assert.Equal(["Sat 1 Pending", "Wed 2 Pending"], Times(after));
        Assert.Equal(after.GetRawText(), (await OkAsync(await me.GetAsync(FormUrl))).GetRawText());

        // D-55: the old tick is gone, taught-before and admin-allowed courses stay, the removed course is not added.
        await using (var db = database.CreateContext())
        {
            var entries = await db.Eligibilities.Where(e => e.InstructorId == one && e.TermId == term).Select(e => new { e.CourseGroupId, e.Source, e.CarriedFromTermId }).ToListAsync();
            Assert.Equal(new[] { (taught, EligibilitySource.TaughtBefore), (allowed, EligibilitySource.AllowedByAdmin), (unticked, EligibilitySource.Ticked) }.Order(),
                entries.Select(e => (e.CourseGroupId, e.Source)).Order());
            Assert.Equal(1, await db.InstructorPreferences.CountAsync(p => p.InstructorId == one && p.TermId == term));
            Assert.Equal(1, await db.InstructorPreferences.CountAsync(p => p.InstructorId == one && p.TermId == earlier));   // the earlier term keeps its answers
            Assert.True(await db.Eligibilities.AnyAsync(e => e.InstructorId == one && e.TermId == earlier && e.CourseGroupId == offered));
        }
        var answer = await AnswerAsync(admin, one);
        Assert.Equal("Submitted", answer.GetProperty("status").GetString());
        Assert.Equal(removed, Assert.Single(answer.GetProperty("tickedButRemoved").EnumerateArray()).GetProperty("courseGroupId").GetInt32());
        Assert.Equal(2, answer.GetProperty("pendingUnavailable").GetArrayLength());

        // Sent again without the removed course: no longer shown to the administrator, and a withdrawn time is gone.
        Assert.Equal(["Wed 2 Pending"], Times(await OkAsync(await me.PutAsJsonAsync(FormUrl, Answers([offered], times: [(TeachingDays.Wed, 2)])))));
        answer = await AnswerAsync(admin, one);
        Assert.Empty(answer.GetProperty("tickedButRemoved").EnumerateArray());
        Assert.Single(answer.GetProperty("pendingUnavailable").EnumerateArray());
    }

    [DbFact]
    public async Task Wrong_answers_are_refused_and_change_nothing()
    {
        await StartAsync();
        var me = await SignInAsync("one");
        var before = (await OkAsync(await me.GetAsync(FormUrl))).GetRawText();
        object[] wrong =
        [
            new { },
            Answers([notTimetabled]), Answers([placeholder]), Answers([notOffered]), Answers([999999]),
            Answers(slots: [0]), Answers(slots: [7]),
            Answers(times: [(TeachingDays.Sun, 0)]), Answers(times: [(TeachingDays.Sun, 7)]), Answers(times: [(TeachingDays.None, 1)]),
            Answers(times: [(TeachingDays.Sun | TeachingDays.Wed, 1)]),
            Answers(priority: "Money"),
            new { courseGroupIds = new[] { offered }, preferredSlots = new[] { 1 }, priority = "Time", unavailableTimes = Array.Empty<object>() },   // no Saturday answer
            new { courseGroupIds = new[] { offered }, preferredSlots = new[] { 1 }, okWithSaturday = true, priority = "Time", unavailableTimes = new object?[] { null } },
        ];
        foreach (var body in wrong) await ProblemAsync(await me.PutAsJsonAsync(FormUrl, body), HttpStatusCode.BadRequest);
        Assert.Equal(before, (await OkAsync(await me.GetAsync(FormUrl))).GetRawText());
        await ProblemAsync(await me.PutAsJsonAsync("/api/my/preference-forms/999999", Answers()), HttpStatusCode.NotFound);

        await using (var db = database.CreateContext())
            await db.Instructors.Where(i => i.Id == one).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsActive, false));
        await ProblemAsync(await me.PutAsJsonAsync(FormUrl, Answers()), HttpStatusCode.Conflict);   // no longer in planning
    }

    [DbFact]
    public async Task An_instructor_reads_and_writes_only_their_own_form()
    {
        await StartAsync();
        var (first, second) = (await SignInAsync("one"), await SignInAsync("two"));
        await OkAsync(await first.PutAsJsonAsync(FormUrl, Answers([offered], [1], times: [(TeachingDays.Mon, 4)])));
        var mine = (await OkAsync(await first.GetAsync(FormUrl))).GetRawText();

        // An instructor ID in the query or the body is ignored: the account decides.
        var other = await OkAsync(await second.GetAsync($"{FormUrl}?instructorId={one}"));
        Assert.DoesNotContain(Courses(other), c => c.Value.Ticked);
        Assert.Empty(other.GetProperty("unavailableTimes").EnumerateArray());
        foreach (var unanswered in new[] { "submittedAt", "carriedFromTerm", "okWithSaturday", "priority" })   // DATA-005: no invented answers
            Assert.Equal(JsonValueKind.Null, other.GetProperty(unanswered).ValueKind);
        await OkAsync(await second.PutAsJsonAsync($"{FormUrl}?instructorId={one}", new
        {
            instructorId = one, courseGroupIds = new[] { unticked }, preferredSlots = new[] { 6 }, okWithSaturday = false, priority = "Course",
            unavailableTimes = new[] { new { day = "Tue", slot = 5 } },
        }));
        Assert.Equal(mine, (await OkAsync(await first.GetAsync(FormUrl))).GetRawText());
        Assert.Equal(["Tue 5 Pending"], Times(await OkAsync(await second.GetAsync(FormUrl))));

        // The administrator's side is closed to instructors, the form to everyone else.
        foreach (var url in new[] { AnswersUrl, $"/api/instructors/{two}/unavailable-times?termId={term}" })
            Assert.Equal(HttpStatusCode.Forbidden, (await first.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await first.PostAsJsonAsync(DecisionUrl(one), Decision([(TeachingDays.Mon, 4)]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await first.PutAsJsonAsync(DeadlineUrl, new { deadline = (string?)null })).StatusCode);
        foreach (var user in new[] { "admin", "dean" })
            Assert.Equal(HttpStatusCode.Forbidden, (await (await SignInAsync(user)).GetAsync(FormUrl)).StatusCode);
    }

    [DbFact]
    public async Task Two_forms_sent_at_once_are_saved_one_after_the_other()
    {
        await StartAsync();
        var me = await SignInAsync("one");
        var replies = await Task.WhenAll(Enumerable.Range(1, 6).Select(slot =>
            me.PutAsJsonAsync(FormUrl, Answers([offered], [slot], times: [(TeachingDays.Mon, 1)]))));
        Assert.All(replies, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        await using var db = database.CreateContext();
        Assert.Equal(1, await db.InstructorPreferences.CountAsync(p => p.InstructorId == one && p.TermId == term));
        Assert.Equal(1, await db.InstructorUnavailabilities.CountAsync(u => u.InstructorId == one && u.TermId == term));
    }

    // ---------- Unavailable times: pending has no effect ----------

    [DbFact]
    public async Task A_pending_time_has_no_effect_until_the_administrator_approves_it()
    {
        await StartAsync();
        var (admin, me) = (await SignInAsync("admin"), await SignInAsync("one"));
        async Task<int> Hc006Async() => (await OkAsync(await admin.GetAsync($"/api/versions/{versionId}/evaluation"))).GetRawText().Split("\"HC-006\"").Length - 1;
        async Task<int> InputAsync()
        {
            await using var db = database.CreateContext();
            return (await new ProblemInstanceBuilder(db).BuildAsync(term)).Instructors.Single(i => i.Id == one).Unavailable.Count;   // what the runs and the evaluator read
        }
        var without = await Hc006Async();

        // The instructor asks for a time at which they teach in the stored version, and for a free one.
        var asked = new[] { (day, 1), (day, 6) };
        await OkAsync(await me.PutAsJsonAsync(FormUrl, Answers([offered], times: asked)));
        Assert.Equal(without, await Hc006Async());
        Assert.Equal(0, await InputAsync());
        var unavailable = $"/api/instructors/{one}/unavailable-times";
        Assert.Empty((await OkAsync(await admin.GetAsync($"{unavailable}?termId={term}"))).EnumerateArray());

        // The submit check ignores it too, up to the approval below.
        var copy = (await OkAsync(await admin.PostAsJsonAsync($"/api/versions/{versionId}/copy", new { name = "Sample copy" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await OkAsync(await admin.PostAsJsonAsync($"/api/versions/{copy}/submit", new { }));

        // Approving a time that breaks stored versions needs a confirmation; a free time doesn't (D-83).
        var ask = await ProblemAsync(await admin.PostAsJsonAsync(DecisionUrl(one), Decision([(day, 1)])), HttpStatusCode.Conflict);
        Assert.Equal(new[] { versionId, copy }.Order(), ask.GetProperty("affectedVersions").EnumerateArray().Select(v => v.GetProperty("id").GetGuid()).Order());
        Assert.Equal(0, await InputAsync());
        await OkAsync(await admin.PostAsJsonAsync(DecisionUrl(one), Decision([(day, 6)])), HttpStatusCode.NoContent);
        Assert.Equal(1, await InputAsync());
        await OkAsync(await admin.PostAsJsonAsync(DecisionUrl(one), Decision([(day, 1)], confirm: true)), HttpStatusCode.NoContent);
        Assert.Equal(2, await InputAsync());
        Assert.True(await Hc006Async() > without);
        var second = (await OkAsync(await admin.PostAsJsonAsync($"/api/versions/{versionId}/copy", new { name = "Sample copy 2" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Contains("HC-006", await (await admin.PostAsJsonAsync($"/api/versions/{second}/submit", new { })).Content.ReadAsStringAsync());

        // Sent again, a new time is pending. An approved one stays, also when it is left out: only the administrator removes it (D-25).
        Assert.Equal([$"{day} 1 Approved", $"{day} 2 Pending", $"{day} 6 Approved"],
            Times(await OkAsync(await me.PutAsJsonAsync(FormUrl, Answers([offered], times: [(day, 1), (day, 2)])))));
        Assert.Equal([$"{day} 1 Approved", $"{day} 6 Approved"], Times(await OkAsync(await me.PutAsJsonAsync(FormUrl, Answers([offered])))));
        Assert.Equal(2, await InputAsync());
    }

    [DbFact]
    public async Task Decisions_need_a_pending_time_and_a_rejected_one_stays_visible()
    {
        await StartAsync();
        var (admin, me) = (await SignInAsync("admin"), await SignInAsync("two"));
        await OkAsync(await me.PutAsJsonAsync(FormUrl, Answers(times: [(TeachingDays.Mon, 1), (TeachingDays.Mon, 2), (TeachingDays.Mon, 3)])));

        await ProblemAsync(await admin.PostAsJsonAsync(DecisionUrl(two), Decision([(TeachingDays.Mon, 1)], [(TeachingDays.Mon, 1)])), HttpStatusCode.BadRequest);   // in both lists
        await ProblemAsync(await admin.PostAsJsonAsync(DecisionUrl(two), Decision([(TeachingDays.Mon, 7)])), HttpStatusCode.BadRequest);
        await ProblemAsync(await admin.PostAsJsonAsync(DecisionUrl(two), new { }), HttpStatusCode.BadRequest);
        // One time was never asked for: nothing is decided, not even the other one.
        await ProblemAsync(await admin.PostAsJsonAsync(DecisionUrl(two), Decision([(TeachingDays.Mon, 1), (TeachingDays.Tue, 1)])), HttpStatusCode.Conflict);
        await ProblemAsync(await admin.PostAsJsonAsync(DecisionUrl(999999), Decision([])), HttpStatusCode.NotFound);
        Assert.Equal(3, (await AnswerAsync(admin, two)).GetProperty("pendingUnavailable").GetArrayLength());

        await OkAsync(await admin.PostAsJsonAsync(DecisionUrl(two), Decision([(TeachingDays.Mon, 1)], [(TeachingDays.Mon, 2)])), HttpStatusCode.NoContent);
        Assert.Equal(["Mon 1 Approved", "Mon 2 Rejected", "Mon 3 Pending"], Times(await OkAsync(await me.GetAsync(FormUrl))));
        // An approved time can't be rejected afterwards through this endpoint.
        await ProblemAsync(await admin.PostAsJsonAsync(DecisionUrl(two), Decision([], [(TeachingDays.Mon, 1)])), HttpStatusCode.Conflict);

        // D-84: a rejected time waits for nobody, stays when the form is sent without it, and waits again when it is asked for again.
        await ProblemAsync(await admin.PostAsJsonAsync(DecisionUrl(two), Decision([(TeachingDays.Mon, 2)])), HttpStatusCode.Conflict);
        Assert.Equal(1, (await AnswerAsync(admin, two)).GetProperty("pendingUnavailable").GetArrayLength());
        Assert.Equal(["Mon 1 Approved", "Mon 2 Rejected"], Times(await OkAsync(await me.PutAsJsonAsync(FormUrl, Answers()))));
        Assert.Equal(["Mon 1 Approved", "Mon 2 Pending"], Times(await OkAsync(await me.PutAsJsonAsync(FormUrl, Answers(times: [(TeachingDays.Mon, 2)])))));
        // The administrator can still enter a rejected time.
        await OkAsync(await admin.PostAsJsonAsync(DecisionUrl(two), Decision([], [(TeachingDays.Mon, 2)])), HttpStatusCode.NoContent);
        await OkAsync(await admin.PutAsJsonAsync($"/api/instructors/{two}/unavailable-times", new { termId = term, times = Slots([(TeachingDays.Mon, 2)]) }));
        Assert.Equal(["Mon 2 Approved"], Times(await OkAsync(await me.GetAsync(FormUrl))));
    }

    [DbFact]
    public async Task The_unavailable_times_screen_neither_approves_nor_deletes_pending_requests()
    {
        await StartAsync();
        var (admin, me) = (await SignInAsync("admin"), await SignInAsync("two"));
        await OkAsync(await me.PutAsJsonAsync(FormUrl, Answers(times: [(TeachingDays.Mon, 1), (TeachingDays.Mon, 2)])));
        var url = $"/api/instructors/{two}/unavailable-times";
        Task<HttpResponseMessage> PutAsync(params (TeachingDays, int)[] times) => admin.PutAsJsonAsync(url, new { termId = term, times = Slots(times) });

        Assert.Single((await OkAsync(await PutAsync((TeachingDays.Thu, 6)))).EnumerateArray());
        Assert.Equal(["Mon 1 Pending", "Mon 2 Pending", "Thu 6 Approved"], Times(await OkAsync(await me.GetAsync(FormUrl))));
        // Entering a requested time is the approval of that time only (D-25); clearing the list keeps the other request.
        Assert.Single((await OkAsync(await PutAsync((TeachingDays.Mon, 1)))).EnumerateArray());
        Assert.Equal(["Mon 1 Approved", "Mon 2 Pending"], Times(await OkAsync(await me.GetAsync(FormUrl))));
        Assert.Empty((await OkAsync(await PutAsync())).EnumerateArray());
        Assert.Equal(["Mon 2 Pending"], Times(await OkAsync(await me.GetAsync(FormUrl))));
    }

    // ---------- Other ways answers arrive ----------

    [DbFact]
    public async Task The_form_file_keeps_answers_sent_in_the_system_and_a_new_term_carries_them_over()
    {
        await StartAsync();
        var (admin, me) = (await SignInAsync("admin"), await SignInAsync("one"));
        await OkAsync(await me.PutAsJsonAsync(FormUrl, Answers([unticked], [4], times: [(TeachingDays.Mon, 1)])));

        // D-52: the Google Form file has answers of both instructors; the ones sent in the system win.
        var reference = ImportReference.Load() with
        {
            FormNameToInstructor = new() { ["Sample one"] = "Sample one", ["Sample two"] = "Sample two" },
            FormCourseTitles = new() { ["Offered"] = "Offered" }, FormSpecialTopics = [],
        };
        var path = Path.Combine(Path.GetTempPath(), $"htu-form-{Guid.NewGuid():N}.xlsx");
        try
        {
            using (var wb = new XLWorkbook())
            {
                var ws = wb.AddWorksheet(FormImporter.Sheet);
                foreach (var (row, name) in new[] { (2, "Sample one"), (3, "Sample two") })
                    foreach (var (column, value) in new[] { (2, name), (3, "Offered"), (4, "08:30 - 10:00"), (5, "Yes"), (6, "Time") }) ws.Cell(row, column).Value = value;
                wb.SaveAs(path);
            }
            await using var db = database.CreateContext();
            var report = await new FormImporter(db, reference).ImportAsync(await db.Terms.SingleAsync(t => t.Id == term), path, new Dictionary<string, Rank>());
            Assert.Contains(report.Issues, i => i.Kind == "Skipped: answered in the system");
        }
        finally { File.Delete(path); }
        var form = await OkAsync(await me.GetAsync(FormUrl));
        Assert.Equal([unticked], Courses(form).Where(c => c.Value.Ticked).Select(c => c.Key));
        Assert.Equal(4, form.GetProperty("preferredSlots")[0].GetInt32());
        Assert.Equal("Submitted", (await AnswerAsync(admin, one)).GetProperty("status").GetString());
        Assert.Equal("Imported", (await AnswerAsync(admin, two)).GetProperty("status").GetString());

        // D-55: the next term starts closed, with these answers as carried over and without the unavailable time.
        var next = (await OkAsync(await admin.PostAsJsonAsync("/api/terms", new { kind = "Spring", academicYearStart = 2026 }), HttpStatusCode.Created)).GetProperty("id").GetInt32();
        await using (var db = database.CreateContext())
        {
            var carried = await db.InstructorPreferences.SingleAsync(p => p.InstructorId == one && p.TermId == next);
            Assert.Null(carried.SubmittedAt);
            Assert.Equal(term, carried.CarriedFromTermId);
            Assert.False(await db.InstructorUnavailabilities.AnyAsync(u => u.TermId == next));
            Assert.Null((await db.Terms.SingleAsync(t => t.Id == next)).PreferenceDeadline);
        }
    }

    // ---------- Requests and answers ----------

    private static object[] Slots((TeachingDays Day, int Slot)[] times) => times.Select(t => (object)new { day = t.Day.ToString(), slot = t.Slot }).ToArray();

    private static object Answers(int[]? courses = null, int[]? slots = null, bool saturday = true, string priority = "Time", (TeachingDays, int)[]? times = null) =>
        new { courseGroupIds = courses ?? [], preferredSlots = slots ?? [], okWithSaturday = saturday, priority, unavailableTimes = Slots(times ?? []) };

    private static object Decision((TeachingDays, int)[] approve, (TeachingDays, int)[]? reject = null, bool confirm = false) =>
        new { approve = Slots(approve), reject = Slots(reject ?? []), confirm };

    private static Dictionary<int, (bool Ticked, bool Removed)> Courses(JsonElement form) => form.GetProperty("courses").EnumerateArray()
        .ToDictionary(c => c.GetProperty("courseGroupId").GetInt32(), c => (c.GetProperty("ticked").GetBoolean(), c.GetProperty("removedByAdmin").GetBoolean()));

    private static string[] Times(JsonElement form) => form.GetProperty("unavailableTimes").EnumerateArray()
        .Select(t => $"{t.GetProperty("day").GetString()} {t.GetProperty("slot").GetInt32()} {t.GetProperty("status").GetString()}").ToArray();

    private async Task<JsonElement> AnswerAsync(HttpClient admin, int instructor) =>
        (await OkAsync(await admin.GetAsync(AnswersUrl))).EnumerateArray().Single(a => a.GetProperty("instructorId").GetInt32() == instructor);

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {body}");
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var problem = await OkAsync(response, expected);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return problem;
    }

    private async Task<HttpClient> SignInAsync(string userName)
    {
        var client = factory!.CreateClient();
        await OkAsync(await client.PostAsJsonAsync("/api/auth/login", new { userName, password = TestPassword }));
        var token = await client.GetFromJsonAsync<JsonElement>("/api/auth/antiforgery");
        client.DefaultRequestHeaders.Add(token.GetProperty("headerName").GetString()!, token.GetProperty("token").GetString());
        return client;
    }

    /// <summary>
    /// Accounts admin, dean, one and two; an earlier term with answers of instructor one, carried over to the sample term;
    /// and a Manual draft in which instructor one teaches "Offered" in slot 1.
    /// </summary>
    private async Task StartAsync(bool open = true)
    {
        await database.ResetAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__Timetabling", TestDatabase.ConnectionString);
        factory = new WebApplicationFactory<Program>();
        await using var db = database.CreateContext();
        var old = new Term { Name = "Sample earlier term", Kind = TermKind.Fall, AcademicYearStart = 2025 };
        var now = new Term { Name = "Sample term", Kind = TermKind.Fall, AcademicYearStart = 2026, PreferenceDeadline = open ? DateTimeOffset.UtcNow.AddDays(1) : null };
        CourseGroup Course(string label) => new() { Label = label, Title = $"Sample {label}", SectionLimit = 24 };
        var courses = new[] { "Offered", "Removed", "Taught", "Allowed", "Unticked", "Not timetabled", "Placeholder", "Not offered" }.Select(Course).ToArray();
        courses[5].IsTimetabled = false;
        courses[6].IsPlaceholder = true;
        var people = new[] { "Sample one", "Sample two" }.Select(n => new Instructor { Name = n, Rank = Rank.AssistantProfessor }).ToArray();
        db.AddRange(old, now);
        db.AddRange(courses);
        db.AddRange(people);
        await db.SaveChangesAsync();
        (earlier, term, one, two) = (old.Id, now.Id, people[0].Id, people[1].Id);
        (offered, removed, taught, allowed) = (courses[0].Id, courses[1].Id, courses[2].Id, courses[3].Id);
        (unticked, notTimetabled, placeholder, notOffered) = (courses[4].Id, courses[5].Id, courses[6].Id, courses[7].Id);

        Eligibility Entry(int course, EligibilitySource source, int inTerm, int? from = null) =>
            new() { InstructorId = one, CourseGroupId = course, Source = source, TermId = inTerm, CarriedFromTermId = from };
        db.AddRange(Entry(offered, EligibilitySource.Ticked, earlier), Entry(offered, EligibilitySource.Ticked, term, earlier),
            Entry(taught, EligibilitySource.TaughtBefore, term), Entry(allowed, EligibilitySource.AllowedByAdmin, term));
        db.AddRange(new InstructorPreference { InstructorId = one, TermId = earlier, PreferredSlots = [1] },
            new InstructorPreference { InstructorId = one, TermId = term, PreferredSlots = [1], CarriedFromTermId = earlier });
        db.Add(new RemovedImportItem { Kind = RemovedItemKind.EligibleCourse, InstructorId = one, CourseGroupId = removed, TermId = term, RemovedAt = DateTimeOffset.UtcNow });
        var section = new Section { Number = 1 };
        db.AddRange(courses.Take(7).Select((c, i) => new Offering { TermId = term, CourseGroupId = c.Id, Sections = i == 0 ? [section] : [] }));
        var pattern = await db.DayPatterns.Where(p => p.ForFallSpring && p.SessionDay == TeachingDays.None).OrderBy(p => p.Id).FirstAsync();
        day = Enum.GetValues<TeachingDays>().First(d => d != TeachingDays.None && pattern.Days.HasFlag(d));
        var hall = await db.Halls.Where(h => !h.HasComputers && h.Capacity >= 24).OrderBy(h => h.Id).FirstAsync();
        await db.SaveChangesAsync();
        versionId = Guid.NewGuid();
        db.Add(new TimetableVersion
        {
            Id = versionId, TermId = term, Name = "Sample version", Origin = VersionOrigin.Manual, CreatedAt = DateTimeOffset.UtcNow,
            Assignments = [new() { SectionId = section.Id, DayPatternId = pattern.Id, StartSlot = 1, HallId = hall.Id, InstructorId = one }],
        });
        await db.SaveChangesAsync();

        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        foreach (var (name, role, instructor) in new[]
                 {
                     ("admin", AppRoles.Admin, (int?)null), ("dean", AppRoles.Dean, null), ("one", AppRoles.Instructor, one), ("two", AppRoles.Instructor, two),
                 })
        {
            var user = new AppUser { UserName = name, CreatedAt = DateTimeOffset.UtcNow, InstructorId = instructor };
            Assert.True((await users.CreateAsync(user, TestPassword)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);
        }
    }
}
