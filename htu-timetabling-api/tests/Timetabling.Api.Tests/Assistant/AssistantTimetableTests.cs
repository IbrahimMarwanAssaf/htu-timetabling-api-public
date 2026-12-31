using Timetabling.Api.Assistant;
using Timetabling.Domain;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Model;

namespace Timetabling.Api.Tests.Assistant;

/// <summary>Which lines of the timetable a question gets, and their totals (FR-045, D-73). All people are invented.</summary>
public sealed class AssistantTimetableTests
{
    private const string Busy = "Zorvan Quillbeck", Low = "Mirelda Al-Demonary", Gone = "Netta Sampelworth";
    private static readonly Dictionary<int, string> People = new() { [1] = Busy, [2] = Low, [3] = Gone };
    private static readonly InstructorNames Names = new(People.Select(p => new KnownInstructor(p.Key, p.Value, [])), []);

    private static readonly AssistantGrid Grid = new(
        Enumerable.Range(0, 6).Select(i => (new TimeOnly(8, 30).AddMinutes(90 * i), new TimeOnly(10, 0).AddMinutes(90 * i))).ToList(),
        new Dictionary<int, HallNames> { [1] = new("S-207", ["S207"]), [2] = new("W10", ["W-B10"]), [9] = new("S-999", []) },
        new Dictionary<int, (string, string)>
        {
            [1] = ("OS", "Operating Systems"), [2] = ("DB", "Database Design & Development"), [3] = ("DB Prog.", "Database Programming"), [4] = ("CRP", "Research Project"),
            [5] = ("Game Design", "Game Design"), [6] = ("English", "English"), [7] = ("Camp", "Entrepreneurship Bootcamp"), [8] = ("NLP", "Language Processing"),
        });

    private static CourseInfo Course(int id, string label, int slots = 1) => new(id, label, 24, false, false, slots, new HashSet<int>());

    /// <summary>OS 1–4, DB 1–2, DB Prog. 1, CRP 1 (online), Game Design 1 (3 hours), English 1 and Bootcamp 1 (other schools).</summary>
    private static readonly ProblemInstance Instance = new(TermKind.Fall, 6,
        [
            new(1, "SUN/WED", TeachingDays.Sun | TeachingDays.Wed, true), new(2, "MON/THU", TeachingDays.Mon | TeachingDays.Thu, true), new(3, "SAT/TUE", TeachingDays.Sat | TeachingDays.Tue, true),
            new(7, "SUN/WED+TUE", TeachingDays.Sun | TeachingDays.Wed, true) { SessionDay = TeachingDays.Tue },
        ],
        [new(1, "S-207", 30, false), new(2, "W10", 30, false)],
        [Course(1, "OS"), Course(2, "DB"), Course(3, "DB Prog."), Course(4, "CRP") with { IsOnline = true }, Course(5, "Game Design", 2), Course(6, "English") with { IsPlaceholder = true },
            Course(7, "Camp", 2) with { IsPlaceholder = true, IsBootcamp = true }],
        [new(11, 1, 1, 24, 0), new(12, 1, 2, 24, 0), new(13, 1, 3, 24, 0), new(14, 1, 4, 24, 0), new(21, 2, 1, 24, 0), new(22, 2, 2, 24, 0), new(31, 3, 1, 24, 0), new(41, 4, 1, 24, 0),
            new(51, 5, 1, 24, 0), new(61, 6, 1, 0, 0), new(71, 7, 1, 0, 0)],
        [new(1, Busy, Rank.Lecturer, 5, 3, 1, new HashSet<int>(), new HashSet<int>(), null, new HashSet<(TeachingDays, int)>()), new(2, Low, Rank.Lecturer, 5, 3, 1, new HashSet<int>(), new HashSet<int>(), null, new HashSet<(TeachingDays, int)>())],
        [], new Dictionary<string, RuleConfig>());

    private static readonly Timetable Plan = new(
    [
        new(11, 1, 2, 1, 1), new(12, 3, 2, 1, 1), new(13, 2, 1, 9, null),   // OS 3 is in a hall that is deactivated now; OS 4 is not scheduled
        new(21, 3, 6, 2, 2), new(22, 1, 2, 2, 3),                          // DB 2: somebody who is deactivated now
        new(31, 2, 4, 1, 2), new(41, 1, 6, 1, 1),                          // a hall written for the online CRP is ignored
        new(51, 2, 5, 2, null), new(61, 2, 3, null, null), new(71, 7, 1, null, null, 4),
    ]);

    private static readonly AssistantTimetable Table = new(
        new AssistantVersion(TermKind.Fall, 2026, VersionStatus.Draft, VersionOrigin.Manual, Instance, new EvaluationContext(Instance, Plan), new([], [], [], []), null!, Grid), Grid, id => People[id]);

    private static IReadOnlySet<int> PeopleIn(string text) => Names.Mentioned(text, AssistantPrompt.FixedWords);

    private static string[] Ask(string question, params (string Question, string Answer)[] history) => AskIn(5000, question, history);
    private static string[] AskIn(int room, string question, params (string Question, string Answer)[] history) =>
        [.. Table.Choose(question, PeopleIn(question), [.. history.Select(h => new AssistantExchange(h.Question, h.Answer))], PeopleIn).Write(room, 3)];

    private const string Os1 = "OS 1: Sunday and Wednesday 10:00–11:30, hall S-207, " + Busy + ".";
    private const string Os2 = "OS 2: Saturday and Tuesday 10:00–11:30, hall S-207, " + Busy + ".";
    private const string Os3 = "OS 3: Monday and Thursday 08:30–10:00, hall S-999, no instructor.";
    private const string Os4 = "OS 4: not scheduled.";
    private const string Db1 = "DB 1: Saturday and Tuesday 16:00–17:30, hall W10, " + Low + ".";
    private const string Db2 = "DB 2: Sunday and Wednesday 10:00–11:30, hall W10, " + Gone + ".";
    private const string Prog = "DB Prog. 1: Monday and Thursday 13:00–14:30, hall S-207, " + Low + ".";
    private const string Crp = "CRP 1: Sunday and Wednesday 16:00–17:30, online, " + Busy + ".";
    private const string Game = "Game Design 1: Monday and Thursday 14:30–17:30 (3-hour block), hall W10, no instructor.";
    private const string English = "English 1: Monday and Thursday 11:30–13:00, no hall, taught by another school.";
    private const string Camp = "Camp 1: Sunday and Wednesday 08:30–11:30 (3-hour block), and a 1-hour session on Tuesday in the slot 13:00–14:30, no hall, taught by another school.";

    private static string Head(int n, string what) => $"Timetable: {n} of {n} {what} are shown.";

    /// <summary>FR-015: "the overflow slot" is the one the administrator chose; without a choice it is the last one (D-03).</summary>
    [Fact]
    public void The_overflow_slot_of_a_question_is_the_stored_one()
    {
        string[] AskWith(AssistantGrid grid) => [.. new AssistantTimetable(
            new AssistantVersion(TermKind.Fall, 2026, VersionStatus.Draft, VersionOrigin.Manual, Instance, new EvaluationContext(Instance, Plan), new([], [], [], []), null!, grid), grid, id => People[id])
            .Choose("What is in the overflow slot?", PeopleIn(""), [], PeopleIn).Write(5000, 3)];
        Assert.Contains(Db1, AskWith(Grid));
        Assert.DoesNotContain(Os1, AskWith(Grid));
        Assert.Contains(Os1, AskWith(Grid with { OverflowSlot = 2 }));
        Assert.DoesNotContain(Db1, AskWith(Grid with { OverflowSlot = 2 }));
    }

    [Fact]
    public void A_question_about_an_instructor_gets_all_their_sections()
    {
        Assert.Equal([Head(3, $"sections taught by {Busy}"), Os1, Crp, Os2], Ask("What does Quillbeck teach?"));
        Assert.Equal([Head(1, $"sections taught by {Gone}"), Db2], Ask("When does Netta teach?"));
        Assert.Equal(2, Ask("Do Quillbeck and Mirelda teach?").Count(f => f.StartsWith("Timetable", StringComparison.Ordinal)));
    }

    public static TheoryData<string, string, string[]> Questions => new()
    {
        { "Who teaches OS?", "sections of OS", [Os1, Os2, Os3, Os4] },
        { "Who teaches OS 3?", "sections of OS 3", [Os3] },
        { "Who teaches os section 1 and 2?", "sections of OS 1 or OS 2", [Os1, Os2] },
        { "When is section 2 of OS?", "sections of OS 2", [Os2] },
        { "When is DB Prog?", "sections of DB Prog.", [Prog] },                              // not DB
        { "When is OS at 10:00?", "sections of OS at 10:00–11:30", [Os1, Os2] },             // 10 is no section number
        { "What is in S 207?", "sections in hall S-207", [Os1, Prog, Os2] },                 // the hall of an online section doesn't count
        { "What is in hall W-B10?", "sections in hall W10", [Db2, Game, Db1] },
        { "Who teaches on Saturday?", "sections on Saturday", [Os2, Db1] },
        { "What is on Tuesdays?", "sections on Tuesday", [Os2, Db1, Camp] },                 // the Bootcamp session
        { "What is on sunday at 2 pm?", "sections on Sunday at 13:00–14:30", [] },
        { "What is on tuesday at 1 pm?", "sections on Tuesday at 13:00–14:30", [Camp] },
        { "Anything on Monday after 14:00?", "sections on Monday at 14:30–16:00 or 16:00–17:30", [Game] },
        { "Anything on Thu between 10 and 13:00?", "sections on Thursday at 10:00–11:30 or 11:30–13:00", [English] },
        { "Anything on Monday after 12?", "sections on Monday at 13:00–14:30 or 14:30–16:00 or 16:00–17:30", [Prog, Game] },
        { "What is on Wednesday at 8?", "sections on Wednesday at 08:30–10:00", [Camp] },
        { "Look at 3 instructors: who teaches OS 1?", "sections of OS 1", [Os1] },
        { "What is at 16:00-17:30?", "sections at 16:00–17:30", [Crp, Game, Db1] },          // also the second half of a 3-hour block
        { "Which sections are in the last time slot?", "sections at 16:00–17:30", [Crp, Game, Db1] },
        { "Which sections are online?", "online sections", [Crp] },
        { "Which sections are not scheduled?", "not scheduled sections", [Os4] },
        { "Which sections belong to other schools?", "sections of other schools", [English, Camp] },
        { "When is the Bootcamp?", "sections of Camp", [Camp] },
        { "Which 3-hour blocks are there?", "3-hour sections", [Game, Camp] },
        { "Which OS sections have no instructor?", "sections of OS without an instructor", [Os3] },
    };

    [Theory]
    [MemberData(nameof(Questions))]
    public void A_question_gets_the_sections_that_fit_with_the_total(string question, string what, string[] lines)
    {
        string[] expected = [lines.Length == 0 ? $"Timetable: this version has 0 {what}." : Head(lines.Length, what), .. lines];
        Assert.Equal(expected, Ask(question));
    }

    [Theory]
    [InlineData("Does this version break any hard rules?")]
    [InlineData("Which acceptance targets are met and which are not?")]
    [InlineData("Which soft goals cost the most penalty?")]
    [InlineData("Which sections have no instructor?")]
    [InlineData("Which instructors have the highest and the lowest load?")]
    [InlineData("Is HC-001 or SC-014 broken after 3 runs?")]
    [InlineData("When is section 3?")]   // every course has one
    public void A_question_without_timetable_content_gets_no_lines(string question)
    {
        Assert.Empty(Ask(question));
        Assert.Empty(Ask("What are their loads?", ("Who teaches OS?", $"{Busy}.")));
        Assert.Empty(Ask("Does this timetable break a rule on sections and times?", ("Who teaches OS?", $"{Busy}.")));
    }

    /// <summary>"None" is said only with the exact total 0, and the parts explain it.</summary>
    [Fact]
    public void Nothing_that_fits_gives_the_total_0_and_the_parts()
    {
        Assert.Equal([$"Timetable: this version has 0 sections taught by {Busy} on Monday.", Head(3, $"sections taught by {Busy}"), Os1, Crp, Os2], Ask("Does Quillbeck teach on Monday?"));
        Assert.Equal(["This term has no section OS 9.", Head(4, "sections of OS"), Os1, Os2, Os3, Os4], Ask("Who teaches OS 9?"));
        Assert.Contains("Friday is not a teaching day of the time grid.", Ask("Who teaches on Friday?"));
        Assert.Equal(["Timetable: this version has 0 sections at that time, which is outside the time grid."], Ask("What is at 20:00?"));
    }

    [Fact]
    public void A_course_that_is_not_offered_is_said_and_not_replaced_by_the_earlier_messages() =>
        Assert.Equal(["NLP has no sections in this term."], Ask("When is NLP?", ("Who teaches OS?", $"{Busy}.")));

    [Fact]
    public void A_course_can_be_named_by_its_title() =>
        Assert.Equal(["DB is the short name of the course Database Design & Development.", Head(2, "sections of DB"), Db1, Db2], Ask("Who teaches database design and development?"));

    [Fact]
    public void They_are_the_people_and_things_of_the_newest_messages()
    {
        // The section of the question, then the people of the answer. A section is written once.
        Assert.Equal([Head(1, "sections of OS 1"), Os1, Head(3, $"sections taught by {Busy}") + " Already listed above: 1.", Crp, Os2], Ask("What else do they teach?", ("Who teaches OS 1?", $"{Busy} teaches it.")));
        // Sections that only the answer names; the older exchange is not needed.
        Assert.Equal([Head(2, "sections named in the earlier answer"), Game, Os3],
            Ask("When are they?", ("Who teaches DB?", $"{Low}."), ("Which sections have no instructor?", "OS 3 and Game Design 1.")));
        Assert.Equal([Head(1, "sections of OS 3"), Os3], Ask("And section 3?", ("Who teaches OS?", "Two people.")));
        Assert.Equal([Head(1, "sections of OS 1"), Os1], Ask("Where?", ("Who teaches OS 1?", "Nobody knows.")));
    }

    /// <summary>The new question decides which sections fit; the earlier messages only decide which come first.</summary>
    [Fact]
    public void The_question_counts_more_than_the_earlier_messages() =>
        Assert.Equal(["Timetable: 4 of 4 sections on Sunday are shown. 2 of the 4 have an instructor, a course or a hall of the earlier messages; they come first.", Os1, Crp, Db2, Camp],
            Ask("And on Sunday?", ("What does Quillbeck teach on Saturday?", "OS 2.")));

    /// <summary>Otherwise other people's sections look like the answer about this person.</summary>
    [Fact]
    public void It_is_said_when_nothing_belongs_to_the_earlier_messages() =>
        Assert.Equal("0 of the 4 have an instructor, a course or a hall of the earlier messages.", Ask("And on Monday?", ("What does Netta teach?", "DB 2."))[0].Split("are shown. ")[1]);

    [Fact]
    public void Which_of_them_have_no_instructor_keeps_only_those() =>
        Assert.Equal([Head(1, "sections of OS without an instructor"), Os3], Ask("Which of these sections have no instructor?", ("Who teaches OS?", $"{Busy}.")));

    [Fact]
    public void Lists_without_room_are_counted()
    {
        var cut = AskIn(420, "Do Quillbeck, Mirelda and Netta teach?");
        Assert.Equal("Timetable: 2 more lists were left out, because there was no room.", cut[^1]);
    }

    [Fact]
    public void Long_earlier_answers_do_not_block_the_server()
    {
        string[] answers = [string.Concat(Enumerable.Repeat("OS 1, 2 and 3 at 10:00 - ", 800)), new('1', 20_000), string.Concat(Enumerable.Repeat("section 1, ", 1800)), string.Concat(Enumerable.Repeat("S-", 10_000)), new('-', 20_000)];
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (var a in answers) Ask("When are they?", ("Why?", a), ("Why?", a), ("Why?", a));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
    }

    [Fact]
    public void A_list_that_is_too_long_says_how_much_of_it_is_shown()
    {
        var cut = AskIn(370, "Who teaches OS?");
        Assert.Equal(["Timetable: 2 of 4 sections of OS are shown. This list was shortened.", Os1, Os2], cut);
        for (var room = 0; room < 700; room++) Assert.True(AskIn(room, "Do Quillbeck, Mirelda and Netta teach on Sunday?").Sum(f => f.Length + 3) <= room);
    }

    /// <summary>Nothing about a person but the sections: no rank, no limits, no unavailable times, no section sizes.</summary>
    [Fact]
    public void The_lines_hold_nothing_else_about_a_person()
    {
        var text = string.Join('\n', Questions.SelectMany(q => Ask((string)q[0])));
        foreach (var word in new[] { "Lecturer", "seats", "students", "24", "unavailable", "prefer" }) Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
    }
}
