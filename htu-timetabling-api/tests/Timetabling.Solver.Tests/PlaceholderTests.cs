using Timetabling.Domain;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Model;
using D = Timetabling.Domain.TeachingDays;

namespace Timetabling.Solver.Tests;

/// <summary>
/// Bootcamp patterns (HC-027, D-06) and placeholder events (HC-029, D-09) in the shared evaluator: a tiny valid timetable
/// and one broken one per way of breaking a rule (add-constraint skill). Courses, times and halls are invented.
/// </summary>
public class PlaceholderTests
{
    private const int SunWed = 1, MonThu = 2, SatTue = 3, CampSunWed = 7, CampMonThu = 8;

    internal static readonly PatternInfo[] Patterns =
    [
        new(SunWed, "SUN/WED", D.Sun | D.Wed, true), new(MonThu, "MON/THU", D.Mon | D.Thu, true), new(SatTue, "SAT/TUE", D.Sat | D.Tue, true),
        new(CampSunWed, "SUN/WED+TUE", D.Sun | D.Wed, true) { SessionDay = D.Tue },
        new(CampMonThu, "MON/THU+SAT", D.Mon | D.Thu, true) { SessionDay = D.Sat },
    ];

    private const int SunMonTueWed = 4, MonWed = 5, ThuSat = 6;
    /// <summary>The same list in a Summer term (D-04, D-65): other ordinary patterns, the same two for Bootcamp.</summary>
    internal static readonly PatternInfo[] SummerPatterns =
    [
        .. Patterns[..3].Select(p => p with { Allowed = false }),
        new(SunMonTueWed, "SUN/MON/TUE/WED", D.Sun | D.Mon | D.Tue | D.Wed, true), new(MonWed, "MON/WED", D.Mon | D.Wed, true),
        new(ThuSat, "THU/SAT", D.Thu | D.Sat, true),
        .. Patterns[3..],
    ];
    private static readonly HallInfo[] Halls = [new(1, "ROOM30", 30, true), new(2, "ROOM27", 27, false)];

    private const int Sci = 1, English = 2, Camp = 3, Arabic = 4;
    private static readonly CourseInfo[] Courses =
    [
        new(Sci, "SCI", 24, false, false, 1, new HashSet<int>()),
        new(English, "English", 24, false, false, 1, new HashSet<int>()) { IsPlaceholder = true },
        new(Camp, "Camp", 24, false, false, 2, new HashSet<int>()) { IsPlaceholder = true, IsBootcamp = true },
        new(Arabic, "Arabic", 24, false, false, 1, new HashSet<int>()) { IsPlaceholder = true },
    ];

    private static readonly Dictionary<string, RuleConfig> Weights = new()
    {
        ["SC-001"] = new(true, 1000), ["SC-002"] = new(true, 100), ["SC-004"] = new(true, 500), ["SC-009"] = new(true, 10),
        ["SC-011"] = new(true, 60), ["SC-014"] = new(true, 200), ["SC-018"] = new(true, 400), ["SC-019"] = new(true, 300),
        ["SC-020"] = new(true, 40), ["SC-022"] = new(true, 2000), ["SC-023"] = new(true, 20),
    };

    private static ProblemInstance Instance(params SectionInfo[] sections) => new(TermKind.Fall, 6, Patterns, Halls, Courses, sections,
        [new(1, "T1", Rank.Lecturer, 4, 2, 0, new HashSet<int> { 1, 2, 3, 4 }, new HashSet<int> { 1, 2, 3, 4 },
            new PreferenceInfo(new HashSet<int> { 1 }, false, PreferencePriority.Time), new HashSet<(D, int)>())],
        [new(1, "2022-CS-Y4", 4, [Sci, English, Camp, Arabic], new HashSet<int> { Sci, English, Camp, Arabic })], Weights);

    private static SectionInfo Sec(int id, int course, int size = 0) => new(id, course, id, course == Sci ? 24 : size, 0);
    private static Placement P(int section, int pattern, int slot, int? hall = null, int? teacher = null, int? session = null) =>
        new(section, pattern, slot, hall, teacher, session);

    private static EvaluationResult Eval(ProblemInstance i, params Placement[] p) => Evaluator.Default().Evaluate(i, new Timetable(p));
    private static string[] HardIds(EvaluationResult r) => r.HardViolations.Select(v => v.RuleId).Distinct().Order().ToArray();

    [Theory]
    [InlineData(CampSunWed, 1, 1)]      // session in the first slot of the blocks
    [InlineData(CampSunWed, 1, 6)]      // and in another slot
    [InlineData(CampMonThu, 5, 2)]
    public void HC_027_both_patterns_with_a_session_in_any_slot_are_valid(int pattern, int start, int session) =>
        Assert.Empty(HardIds(Eval(Instance(Sec(1, Camp)), P(1, pattern, start, session: session))));

    [Fact]
    public void HC_027_HC_013_every_way_to_break_a_Bootcamp_placement()
    {
        var i = Instance(Sec(1, Camp));
        Assert.Equal(["HC-027"], HardIds(Eval(i, P(1, SunWed, 1, session: 1))));                 // an ordinary day pair
        Assert.Equal(["HC-027"], HardIds(Eval(i, P(1, CampSunWed, 1))));                         // no session
        Assert.Equal(["HC-027"], HardIds(Eval(i, P(1, CampSunWed, 1, session: 7))));             // a session outside the day
        Assert.Equal(["HC-013"], HardIds(Eval(i, P(1, CampSunWed, 6, session: 1))));             // block 6–7
        var summer = i with { Patterns = Patterns.Select(p => p with { Allowed = false }).ToList() };
        Assert.Equal(["HC-012"], HardIds(Eval(summer, P(1, CampSunWed, 1, session: 1))));        // not in this term
    }

    [Fact]
    public void HC_012_HC_027_other_courses_have_no_Bootcamp_pattern_and_no_session()
    {
        var i = Instance(Sec(1, Sci), Sec(2, English));
        Assert.Equal(["HC-012"], HardIds(Eval(i, P(1, CampSunWed, 1, 1, 1), P(2, MonThu, 1))));
        Assert.Equal(["HC-027"], HardIds(Eval(i, P(1, SunWed, 1, 1, 1), P(2, MonThu, 1, session: 3))));
    }

    [Fact]
    public void Bootcamp_covers_two_slots_on_both_block_days_and_one_on_the_session_day()
    {
        var i = Instance(Sec(1, Sci), Sec(2, Camp));
        bool Clash(int pattern, int slot) => HardIds(Eval(i, P(1, pattern, slot, 1, 1), P(2, CampSunWed, 3, session: 5))).Contains("HC-024");
        Assert.Equal([(SunWed, 3), (SunWed, 4), (SatTue, 5)],
            from p in new[] { SunWed, MonThu, SatTue } from k in Enumerable.Range(1, 6) where Clash(p, k) select (p, k));
        // Two sessions on the same day clash only in the same slot; a session can also meet the other one's day.
        var two = i with { Courses = Courses.Select(c => c.Id == Arabic ? c with { IsBootcamp = true, MeetingSlots = 2 } : c).ToList(),
                           Sections = [Sec(1, Arabic), Sec(2, Camp)] };
        Assert.Contains("HC-024", HardIds(Eval(two, P(1, CampSunWed, 1, session: 5), P(2, CampSunWed, 3, session: 5))));
        Assert.DoesNotContain("HC-024", HardIds(Eval(two, P(1, CampSunWed, 1, session: 4), P(2, CampSunWed, 3, session: 5))));
    }

    [Fact]
    public void HC_024_a_placeholder_is_part_of_the_clash_free_choice()
    {
        // Two SCI sections and one English section: one SCI section stays free of English → a choice exists.
        var i = Instance(Sec(1, Sci), Sec(2, Sci), Sec(3, English));
        Assert.Empty(HardIds(Eval(i, P(1, SunWed, 1, 1, 1), P(2, MonThu, 1, 1, 1), P(3, SunWed, 1))));
        // English at the time of both SCI sections → no student can take both courses.
        Assert.Equal(["HC-024"], HardIds(Eval(i, P(1, SunWed, 1, 1, 1), P(2, SunWed, 1, 2), P(3, SunWed, 1))));
        // A second English section opens a choice again.
        var more = Instance(Sec(1, Sci), Sec(2, Sci), Sec(3, English), Sec(4, English));
        Assert.Empty(HardIds(Eval(more, P(1, SunWed, 1, 1, 1), P(2, SunWed, 1, 2), P(3, SunWed, 1), P(4, SatTue, 1))));
        // Outside the clash group the placeholder blocks nobody.
        var other = i with { ClashGroups = [new(1, "g", 2, [Sci], new HashSet<int> { Sci })] };
        Assert.Empty(HardIds(Eval(other, P(1, SunWed, 1, 1, 1), P(2, SunWed, 1, 2), P(3, SunWed, 1))));
    }

    [Fact]
    public void HC_029_no_instructor_and_only_the_assigned_hall()
    {
        var none = Instance(Sec(1, English));
        Assert.Empty(HardIds(Eval(none, P(1, SunWed, 1))));
        Assert.Equal(["HC-029"], HardIds(Eval(none, P(1, SunWed, 1, hall: 1))));        // a hall nobody assigned
        Assert.Equal(["HC-029"], HardIds(Eval(none, P(1, SunWed, 1, teacher: 1))));     // an SCI instructor

        var assigned = Instance(Sec(1, English) with { AssignedHallId = 2 });
        Assert.Empty(HardIds(Eval(assigned, P(1, SunWed, 1, hall: 2))));
        Assert.Equal(["HC-029"], HardIds(Eval(assigned, P(1, SunWed, 1, hall: 1))));    // another hall
        Assert.Equal(["HC-029"], HardIds(Eval(assigned, P(1, SunWed, 1))));             // left out
    }

    [Fact]
    public void HC_002_HC_004_an_assigned_hall_is_occupied_for_everybody_else()
    {
        var i = Instance(Sec(1, Sci), Sec(2, Camp) with { AssignedHallId = 1 }) with { ClashGroups = [] };
        var camp = P(2, CampSunWed, 1, hall: 1, session: 4);
        Assert.Empty(HardIds(Eval(i, P(1, MonThu, 1, 1, 1), camp)));
        Assert.Equal(["HC-002"], HardIds(Eval(i, P(1, SunWed, 2, 1, 1), camp)));        // second slot of the block
        Assert.Equal(["HC-002"], HardIds(Eval(i, P(1, SatTue, 4, 1, 1), camp)));        // the session
        Assert.Empty(HardIds(Eval(i, P(1, SatTue, 1, 1, 1), camp)));

        // Capacity is checked only when the number of students is known; the 22/24 limit is SCI's own.
        EvaluationResult Size(int n) => Eval(Instance(Sec(1, English, size: n) with { AssignedHallId = 2 }), P(1, SunWed, 1, hall: 2));
        Assert.Empty(HardIds(Size(0)));
        Assert.Empty(HardIds(Size(26)));
        Assert.Equal(["HC-004"], HardIds(Size(28)));
    }

    [Fact]
    public void HC_014_an_agreed_time_is_locked_without_a_base_version()
    {
        var i = Instance(Sec(1, Camp) with { AgreedTime = new StartOption(CampSunWed, 2, 6) });
        Assert.Empty(HardIds(Eval(i, P(1, CampSunWed, 2, session: 6))));
        Assert.Equal(["HC-014"], HardIds(Eval(i, P(1, CampSunWed, 3, session: 6))));
        Assert.Equal(["HC-014"], HardIds(Eval(i, P(1, CampSunWed, 2, session: 5))));    // the session alone moved
        Assert.Equal(["HC-014"], HardIds(Eval(i, P(1, CampMonThu, 2, session: 6))));

        // A proposed time can be locked in a version, as for any section (D-27). The agreed time wins over an older lock.
        var lockOn = new Dictionary<int, SectionLock> { [1] = new(1, true, true, true, CampSunWed, 1, null, null) { SessionSlot = 1 } };
        var proposed = Instance(Sec(1, Camp)) with { Locks = lockOn };
        Assert.Empty(HardIds(Eval(proposed, P(1, CampSunWed, 1, session: 1))));
        Assert.Equal(["HC-014"], HardIds(Eval(proposed, P(1, CampSunWed, 1, session: 2))));
        Assert.Equal([new StartOption(CampSunWed, 1, 1)], Domains.Build(proposed).Single().Times);
        Assert.Empty(HardIds(Eval(i with { Locks = lockOn }, P(1, CampSunWed, 2, session: 6))));
        Assert.Equal([new StartOption(CampSunWed, 2, 6)], Domains.Build(i with { Locks = lockOn }).Single().Times);
    }

    [Fact]
    public void HC_008_a_missing_placeholder_is_reported() =>
        Assert.Equal(["HC-008"], HardIds(Eval(Instance(Sec(1, Sci), Sec(2, English)), P(1, SunWed, 1, 1, 1))));

    /// <summary>
    /// A3–A5, loads and the instructor and hall goals are about SCI's sections: placeholders change none of them. D-65: only
    /// SC-014 (English and Camp at 16:00) and SC-019 (the courses need three day pairs) count them. No Saturday goal.
    /// </summary>
    [Fact]
    public void Placeholders_change_no_acceptance_measure_and_only_the_goals_of_D_65()
    {
        var sci = P(1, SunWed, 1, 1, 1);
        Placement[] others = [P(2, SatTue, 6), P(3, CampMonThu, 5, 1, session: 5), P(4, MonThu, 1, 1)];
        var alone = Instance(Sec(1, Sci));
        var with = Instance(Sec(1, Sci), Sec(2, English), Sec(3, Camp) with { AssignedHallId = 1 }, Sec(4, Arabic, size: 1) with { AssignedHallId = 1 });

        var a = Eval(alone, sci);
        var b = Eval(with, [sci, .. others]);
        Assert.Empty(HardIds(b));
        Assert.Empty(b.UnassignedSectionIds);
        Assert.Equal(a.SoftScores.Select(s => s.RuleId switch
        {
            "SC-014" => s with { Units = 2, Penalty = 400 },
            "SC-019" => s with { Units = 1, Penalty = 300 },
            _ => s,
        }), b.SoftScores);
        // Even one that wrongly has an instructor: HC-029 reports it, and it counts for nobody.
        var wrong = new Timetable([sci, others[0] with { InstructorId = 1 }, .. others[1..]]);
        var m = AcceptanceMeasures.From(with, wrong, Evaluator.Default().Evaluate(with, wrong));
        Assert.Equal((1, 1, 0, 0, 0), (m.SectionsWithPreference, m.SectionsInPreferredSlot, m.SaturdayBreaches, m.Unassigned, m.DoubleBookings));
        Assert.Equal(a.SoftPenalty + 400 + 300, m.SoftPenalty);
        Assert.Equal(new Dictionary<string, int> { ["HC-029"] = 1 }, m.HardByRule);
    }

    private static int Units(string rule, ProblemInstance i, params Placement[] p) => Eval(i, p).SoftScores.Single(s => s.RuleId == rule).Units;

    /// <summary>D-65: SC-014 counts a placeholder only when the system proposes its time; locking a proposed time doesn't make it agreed.</summary>
    [Fact]
    public void SC_014_counts_proposed_times_and_never_agreed_ones()
    {
        var last = P(1, SunWed, 6);
        var proposed = Instance(Sec(1, English));
        Assert.Equal(1, Units("SC-014", proposed, last));
        Assert.Equal(0, Units("SC-014", proposed, P(1, SunWed, 5)));
        Assert.Equal(0, Units("SC-014", Instance(Sec(1, English) with { AgreedTime = new StartOption(SunWed, 6) }), last));
        var locked = proposed with { Locks = new Dictionary<int, SectionLock> { [1] = new(1, true, false, false, SunWed, 6, null, null) } };
        Assert.Equal(1, Units("SC-014", locked, last));
        Assert.Equal(200, Eval(proposed, last).SoftScores.Single(s => s.RuleId == "SC-014").Penalty);   // the existing weight
    }

    /// <summary>One unit per section, as for every 3-hour block, wherever the Bootcamp uses the 16:00 slot (D-66).</summary>
    [Theory]
    [InlineData(4, 5, 0)]      // blocks in slots 4–5, session in 5
    [InlineData(5, 1, 1)]      // blocks in slots 5–6
    [InlineData(1, 6, 1)]      // only the session
    [InlineData(5, 6, 1)]      // both: still one section
    public void SC_014_counts_a_Bootcamp_once(int start, int session, int units)
    {
        Assert.Equal(units, Units("SC-014", Instance(Sec(1, Camp)), P(1, CampSunWed, start, session: session)));
        var agreed = Instance(Sec(1, Camp) with { AgreedTime = new StartOption(CampSunWed, start, session) });
        Assert.Equal(0, Units("SC-014", agreed, P(1, CampSunWed, start, session: session)));
    }

    /// <summary>D-65: the study plan doesn't list placeholders as required courses, so the rule takes them from the clash group.</summary>
    [Fact]
    public void SC_018_counts_every_placeholder_of_a_final_year_group()
    {
        ProblemInstance Group(int year, params SectionInfo[] s) =>
            Instance(s) with { ClashGroups = [new(1, "g", year, [Sci, English, Camp, Arabic], new HashSet<int> { Sci })] };
        var sci = P(1, SunWed, 1, 1, 1);
        var two = Group(4, Sec(1, Sci), Sec(2, English));
        Assert.Equal(1, Units("SC-018", two, sci, P(2, SunWed, 1)));
        Assert.Equal(0, Units("SC-018", two, sci, P(2, SunWed, 2)));
        Assert.Equal(1, Units("SC-018", Group(4, Sec(1, Sci), Sec(2, English) with { AgreedTime = new StartOption(SunWed, 1) }), sci, P(2, SunWed, 1)));
        Assert.Equal(0, Units("SC-018", Group(3, Sec(1, Sci), Sec(2, English)), sci, P(2, SunWed, 1)));
        // A second English section is free; two placeholders are a pair too; a Bootcamp clashes with its session as well.
        Assert.Equal(0, Units("SC-018", Group(4, Sec(1, Sci), Sec(2, English), Sec(3, English)), sci, P(2, SunWed, 1), P(3, MonThu, 1)));
        Assert.Equal(1, Units("SC-018", Group(4, Sec(2, English), Sec(3, Arabic)), P(2, MonThu, 2), P(3, MonThu, 2)));
        var camp = Group(4, Sec(1, Sci), Sec(2, Camp));
        Assert.Equal(1, Units("SC-018", camp, P(1, SatTue, 5, 1, 1), P(2, CampSunWed, 1, session: 5)));
        Assert.Equal(0, Units("SC-018", camp, P(1, SatTue, 5, 1, 1), P(2, CampSunWed, 1, session: 4)));
    }

    [Fact]
    public void SC_019_counts_placeholders_proposed_or_agreed()
    {
        var sci = P(1, SunWed, 1, 1, 1);
        var i = Instance(Sec(1, Sci), Sec(2, English), Sec(3, Arabic));
        Assert.Equal(1, Units("SC-019", i, sci, P(2, MonThu, 1), P(3, SatTue, 1)));
        Assert.Equal(0, Units("SC-019", i, sci, P(2, MonThu, 1), P(3, MonThu, 2)));
        var agreed = Instance(Sec(1, Sci), Sec(2, English), Sec(3, Arabic) with { AgreedTime = new StartOption(SatTue, 1) });
        Assert.Equal(1, Units("SC-019", agreed, sci, P(2, MonThu, 1), P(3, SatTue, 1)));
        // With a second English section the students can stay on two day pairs.
        Assert.Equal(0, Units("SC-019", Instance(Sec(1, Sci), Sec(2, English), Sec(3, Arabic), Sec(4, English)),
            sci, P(2, MonThu, 1), P(3, SatTue, 1), P(4, SatTue, 2)));
    }

    /// <summary>D-66: a Bootcamp is one day pair, that of its 3-hour blocks; its session day is free, but still blocks its slot.</summary>
    [Fact]
    public void SC_019_a_Bootcamp_counts_as_the_day_pair_of_its_blocks()
    {
        var i = Instance(Sec(1, Sci), Sec(2, Camp), Sec(3, English));
        int Fall(Placement sci, Placement english) => Units("SC-019", i, sci, P(2, CampSunWed, 1, session: 1), english);
        Assert.Equal(0, Fall(P(1, SunWed, 4, 1, 1), P(3, MonThu, 1)));     // SUN/WED of the blocks and of SCI is one pair
        Assert.Equal(0, Fall(P(1, SatTue, 4, 1, 1), P(3, SatTue, 5)));
        Assert.Equal(0, Fall(P(1, MonThu, 4, 1, 1), P(3, SunWed, 5)));     // the TUE session costs no third pair
        Assert.Equal(1, Fall(P(1, SatTue, 4, 1, 1), P(3, MonThu, 1)));     // SUN/WED, SAT/TUE and MON/THU
        // Two pairs only, but the choice clashes with the session on TUE in slot 1, so it is no clash-free choice.
        Assert.Equal(1, Fall(P(1, SatTue, 1, 1, 1), P(3, SatTue, 5)));

        // In Summer too the blocks are one day pair of their own: no ordinary Summer pattern has the same days.
        var summer = i with { TermKind = TermKind.Summer, Patterns = SummerPatterns };
        int Summer(int sci, int english) => Units("SC-019", summer, P(1, sci, 4, 1, 1), P(3, english, 5), P(2, CampMonThu, 1, session: 1));
        Assert.Equal(0, Summer(MonWed, MonWed));
        Assert.Equal(0, Summer(ThuSat, ThuSat));
        Assert.Equal(1, Summer(MonWed, ThuSat));
    }

    /// <summary>D-65: Bootcamp has its two patterns in Summer too, and nobody else gets them.</summary>
    [Fact]
    public void HC_027_a_Summer_Bootcamp_uses_the_same_two_patterns()
    {
        var i = Instance(Sec(1, Sci), Sec(2, Camp), Sec(3, English)) with { TermKind = TermKind.Summer, Patterns = SummerPatterns, ClashGroups = [] };
        var ok = new[] { P(1, MonWed, 1, 1, 1), P(2, CampSunWed, 1, session: 6), P(3, ThuSat, 1) };
        Assert.Empty(HardIds(Eval(i, ok)));
        Assert.Empty(HardIds(Eval(i, ok[0], P(2, CampMonThu, 2, session: 1), ok[2])));
        Assert.Equal(["HC-027"], HardIds(Eval(i, ok[0], P(2, SunMonTueWed, 1, session: 6), ok[2])));
        Assert.Equal(["HC-012"], HardIds(Eval(i, P(1, CampSunWed, 4, 1, 1), ok[1], ok[2])));
        Assert.Equal(["HC-012"], HardIds(Eval(i, ok[0], ok[1], P(3, CampMonThu, 1))));
        Assert.Equal(["HC-012"], HardIds(Eval(i, ok[0], ok[1], P(3, SunWed, 1))));         // a Fall pattern

        var d = Domains.Build(i);
        Assert.Equal([SunMonTueWed, MonWed, ThuSat], d[0].Times.Select(t => t.PatternId).Distinct());
        Assert.Equal(d[0].Times, d[2].Times);
        Assert.Equal((60, 30), (d[1].Times.Count, d[1].Times.Count(t => t.PatternId == CampSunWed)));
    }

    /// <summary>D-59: a placeholder's time counts as one change, the Bootcamp session included.</summary>
    [Fact]
    public void SC_013_counts_a_moved_placeholder_once()
    {
        var start = new Timetable([P(1, CampSunWed, 1, session: 1)]);
        var i = Instance(Sec(1, Camp)).ReoptimisedFrom(start, 500);
        foreach (var (now, changes) in new[] { (P(1, CampSunWed, 1, session: 1), 0), (P(1, CampSunWed, 1, session: 2), 1), (P(1, CampMonThu, 3, session: 2), 1) })
        {
            Assert.Equal(changes, ChangeCounts.Between(start, new Timetable([now]), i.OnlineSectionIds()).Total);
            Assert.Equal(changes * 500L, Eval(i, now).SoftPenalty);
        }
    }

    [Fact]
    public void Domains_give_Bootcamp_its_60_options_and_other_courses_none_of_them()
    {
        var d = Domains.Build(Instance(Sec(1, Sci), Sec(2, English), Sec(3, Camp) with { AssignedHallId = 2 }));
        Assert.Equal(18, d[0].Times.Count);
        Assert.Equal(d[0].Times, d[1].Times);
        Assert.Equal(60, d[2].Times.Distinct().Count());
        Assert.All(d[2].Times, t => Assert.True(t.PatternId is CampSunWed or CampMonThu && t.Start is >= 1 and <= 5 && t.SessionSlot is >= 1 and <= 6));
        Assert.Equal((new int?[] { null }, new int?[] { null }), (d[1].Halls.ToArray(), d[1].Instructors.ToArray()), EqualArrays);
        Assert.Equal((new int?[] { 2 }, new int?[] { null }), (d[2].Halls.ToArray(), d[2].Instructors.ToArray()), EqualArrays);
    }

    private static bool EqualArrays((int?[] A, int?[] B) x, (int?[] A, int?[] B) y) => x.A.SequenceEqual(y.A) && x.B.SequenceEqual(y.B);

    [Fact]
    public void Every_domain_check_agrees_with_the_domain()
    {
        var i = Instance(Sec(1, Sci), Sec(2, English), Sec(3, Camp), Sec(4, Arabic) with { AgreedTime = new StartOption(MonThu, 2), AssignedHallId = 1 });
        foreach (var d in Domains.Build(i))
        {
            foreach (var time in from p in Patterns from k in Enumerable.Range(0, 8) from s in new int?[] { null, 0, 1, 6, 7 } select new StartOption(p.Id, k, s))
                Assert.Equal(d.Times.Contains(time), !Domains.CheckTime(i, d.Section, d.Course, time).Any());
            foreach (var hall in new int?[] { null, 1, 2 })
                Assert.Equal(d.Halls.Contains(hall), !Domains.CheckHall(i, d.Section, d.Course, hall).Any());
            foreach (var instructor in new int?[] { null, 1 })
                Assert.Equal(d.Instructors.Contains(instructor), !Domains.CheckInstructor(i, d.Course, instructor).Any());
        }
    }
}
