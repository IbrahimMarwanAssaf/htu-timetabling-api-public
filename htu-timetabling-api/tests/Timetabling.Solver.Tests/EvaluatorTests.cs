using Timetabling.Domain;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Model;
using D = Timetabling.Domain.TeachingDays;

namespace Timetabling.Solver.Tests;

/// <summary>Small hand-made instances; each rule kept and broken (add-constraint skill, NFR-006).</summary>
public class EvaluatorTests
{
    // Patterns: 1 SUN/WED, 2 MON/THU, 3 SAT/TUE (Fall), 4 SUN/MON/TUE/WED (Summer only).
    private static readonly PatternInfo[] Patterns =
    [
        new(1, "SUN/WED", D.Sun | D.Wed, true), new(2, "MON/THU", D.Mon | D.Thu, true),
        new(3, "SAT/TUE", D.Sat | D.Tue, true), new(4, "SUN/MON/TUE/WED", D.Sun | D.Mon | D.Tue | D.Wed, false),
    ];
    // Halls: 1 PC hall 30, 2 no-PC hall 27, 3 PC hall 35 (fixed for course 3).
    private static readonly HallInfo[] Halls = [new(1, "PC30", 30, true), new(2, "ROOM27", 27, false), new(3, "IJC", 35, true)];

    private static CourseInfo Course(int id, string label, bool pcs = false, bool online = false, int slots = 1, int limit = 24, params int[] fixedHalls) =>
        new(id, label, limit, pcs, online, slots, fixedHalls.ToHashSet());

    private static readonly CourseInfo[] Courses =
    [
        Course(1, "A"), Course(2, "B", pcs: true), Course(3, "FoC", fixedHalls: 3), Course(4, "Game", slots: 2), Course(5, "Online", online: true),
    ];

    private static InstructorInfo Teacher(int id, int[]? eligible = null, int[]? ticked = null, PreferenceInfo? pref = null,
        int maxSections = 4, int maxSubjects = 2, int min = 0, (D, int)[]? unavailable = null, Rank rank = Rank.Lecturer) =>
        new(id, $"T{id}", rank, maxSections, maxSubjects, min, (ticked ?? eligible ?? [1, 2, 3, 4, 5]).ToHashSet(),
            (eligible ?? [1, 2, 3, 4, 5]).ToHashSet(), pref, (unavailable ?? []).ToHashSet());

    private static readonly Dictionary<string, RuleConfig> Weights = new()
    {
        ["SC-001"] = new(true, 1000), ["SC-002"] = new(true, 100), ["SC-004"] = new(true, 500), ["SC-009"] = new(true, 10),
        ["SC-014"] = new(true, 200), ["SC-022"] = new(true, 2000),
        ["SC-011"] = new(true, 60), ["SC-018"] = new(true, 400), ["SC-019"] = new(true, 300), ["SC-020"] = new(true, 40),
        ["SC-023"] = new(true, 20),
    };

    private static ClashGroupInfo Group(string name, int[] courses, int year = 2, int[]? required = null) =>
        new(1, name, year, courses, (required ?? courses).ToHashSet());

    private static long Penalty(EvaluationResult r, string id) => r.SoftScores.SingleOrDefault(x => x.RuleId == id)?.Penalty ?? 0;

    private static ProblemInstance Instance(SectionInfo[] sections, InstructorInfo[]? teachers = null, ClashGroupInfo[]? clash = null,
        Dictionary<string, RuleConfig>? rules = null) =>
        new(TermKind.Fall, 6, Patterns, Halls, Courses, sections, teachers ?? [Teacher(1), Teacher(2)], clash ?? [], rules ?? Weights);

    private static SectionInfo Sec(int id, int course, int size = 24, int over = 0) => new(id, course, id, size, over);
    private static Placement P(int section, int pattern, int slot, int? hall, int? teacher) => new(section, pattern, slot, hall, teacher);

    private static EvaluationResult Eval(ProblemInstance i, params Placement[] p) => Evaluator.Default().Evaluate(i, new Timetable(p));
    private static string[] HardIds(EvaluationResult r) => r.HardViolations.Select(v => v.RuleId).Distinct().Order().ToArray();

    [Fact]
    public void A_clean_timetable_has_no_hard_violation()
    {
        var i = Instance([Sec(1, 1), Sec(2, 2)]);
        var r = Eval(i, P(1, 1, 2, 1, 1), P(2, 2, 2, 3, 2));
        Assert.True(r.IsFeasible, string.Join("; ", r.HardViolations.Select(v => v.Message)));
        Assert.Empty(r.UnassignedSectionIds);
    }

    [Fact]
    public void HC_001_instructor_double_booking_including_3_hour_blocks()
    {
        var i = Instance([Sec(1, 1), Sec(2, 4)]);
        Assert.Contains("HC-001", HardIds(Eval(i, P(1, 1, 3, 1, 1), P(2, 1, 2, 3, 1))));      // block 2–3 overlaps slot 3
        Assert.DoesNotContain("HC-001", HardIds(Eval(i, P(1, 1, 4, 1, 1), P(2, 1, 2, 3, 1))));
        Assert.DoesNotContain("HC-001", HardIds(Eval(i, P(1, 2, 2, 1, 1), P(2, 1, 2, 3, 1))));  // other day pair
    }

    [Fact]
    public void HC_002_hall_clash_ignores_online_sections()
    {
        var i = Instance([Sec(1, 1), Sec(2, 1), Sec(3, 5)]);
        Assert.Contains("HC-002", HardIds(Eval(i, P(1, 1, 1, 1, 1), P(2, 1, 1, 1, 2), P(3, 2, 1, null, null))));
        Assert.DoesNotContain("HC-002", HardIds(Eval(i, P(1, 1, 1, 1, 1), P(2, 2, 1, 1, 2), P(3, 1, 1, 1, null))));
    }

    [Fact]
    public void HC_004_capacity_and_HC_011_section_limit()
    {
        var i = Instance([Sec(1, 1, size: 28), Sec(2, 1, size: 25, over: 1), Sec(3, 1, size: 26, over: 1)]);
        var r = Eval(i, P(1, 1, 1, 2, null), P(2, 2, 1, 1, null), P(3, 3, 1, 1, null));
        Assert.Single(r.HardViolations, v => v.RuleId == "HC-004");                // 28 > 27
        Assert.Single(r.HardViolations, v => v.RuleId == "HC-011" && v.SectionIds[0] == 3);   // 26 > 24 + 1
    }

    [Fact]
    public void HC_006_unavailability_is_hard()
    {
        var i = Instance([Sec(1, 1)], [Teacher(1, unavailable: [(D.Wed, 2)])]);
        Assert.Contains("HC-006", HardIds(Eval(i, P(1, 1, 2, 1, 1))));
        Assert.DoesNotContain("HC-006", HardIds(Eval(i, P(1, 1, 3, 1, 1))));
    }

    [Fact]
    public void HC_008_every_section_once()
    {
        var i = Instance([Sec(1, 1), Sec(2, 1)]);
        var r = Eval(i, P(1, 1, 1, 1, 1), P(1, 2, 1, 1, 1));
        Assert.Equal(2, r.HardViolations.Count(v => v.RuleId == "HC-008"));   // 1 twice, 2 missing
    }

    [Fact]
    public void HC_009_eligibility_and_unassigned_is_reported_not_violated()
    {
        var i = Instance([Sec(1, 1), Sec(2, 2)], [Teacher(1, eligible: [1])]);
        var r = Eval(i, P(1, 1, 1, 1, 1), P(2, 2, 1, 1, null));
        Assert.DoesNotContain("HC-009", HardIds(r));
        Assert.Equal([2], r.UnassignedSectionIds);
        Assert.Contains("HC-009", HardIds(Eval(i, P(1, 1, 1, 1, 1), P(2, 2, 1, 1, 1))));
    }

    /// <summary>BR-002, NFR-011: a hall or instructor that was deactivated later isn't in the snapshot, and is reported, not skipped.</summary>
    [Fact]
    public void A_deactivated_instructor_or_hall_and_a_missing_hall_are_hard_violations()
    {
        var i = Instance([Sec(1, 1), Sec(2, 2)]);
        var gone = Eval(i, P(1, 1, 1, 1, 99), P(2, 1, 1, 3, 99));      // also a double booking that nobody can see any more
        Assert.Equal([1, 2], gone.HardViolations.Where(v => v is { RuleId: "HC-009", InstructorId: 99 }).SelectMany(v => v.SectionIds).Order());
        Assert.Empty(gone.UnassignedSectionIds);                        // reported once, as a violation

        var halls = Eval(i, P(1, 1, 1, 99, 1), P(2, 2, 1, null, 2)).HardViolations;
        Assert.Equal(["HC-028", "HC-028"], halls.Select(v => v.RuleId));
        Assert.Contains("deactivated", halls[0].Message);
        Assert.Contains("no hall", halls[1].Message);
    }

    /// <summary>D-68: the hall of an online section stays ignored; FoC without a valid hall is HC-021's case only.</summary>
    [Fact]
    public void HC_028_leaves_online_sections_and_fixed_halls_alone()
    {
        var i = Instance([Sec(1, 5), Sec(2, 5), Sec(3, 3)]);
        Assert.Equal(["HC-021"], Eval(i, P(1, 1, 6, null, 1), P(2, 2, 6, 99, 1), P(3, 3, 1, 99, 2)).HardViolations.Select(v => v.RuleId));
    }

    [Fact]
    public void HC_010_rank_limits_count_sections_and_subjects()
    {
        var i = Instance([Sec(1, 1), Sec(2, 1), Sec(3, 2)], [Teacher(1, maxSections: 2, maxSubjects: 2), Teacher(2, maxSections: 3, maxSubjects: 1)]);
        Assert.Contains("HC-010", HardIds(Eval(i, P(1, 1, 1, 1, 1), P(2, 1, 2, 1, 1), P(3, 1, 3, 1, 1))));   // 3 sections > 2
        Assert.Contains("HC-010", HardIds(Eval(i, P(1, 1, 1, 1, 2), P(2, 1, 2, 1, 2), P(3, 1, 3, 1, 2))));   // 2 subjects > 1
        Assert.DoesNotContain("HC-010", HardIds(Eval(i, P(1, 1, 1, 1, 1), P(2, 1, 2, 1, 1), P(3, 1, 3, 1, 2))));
    }

    [Fact]
    public void HC_012_HC_013_pattern_of_the_term_and_block_inside_the_day()
    {
        var i = Instance([Sec(1, 1), Sec(2, 4)]);
        Assert.Contains("HC-012", HardIds(Eval(i, P(1, 4, 1, 1, null), P(2, 1, 1, 3, null))));   // summer pattern in Fall
        Assert.Contains("HC-013", HardIds(Eval(i, P(1, 1, 1, 1, null), P(2, 1, 6, 3, null))));   // block 6–7
    }

    [Fact]
    public void HC_021_fixed_halls_and_HC_023_computer_halls()
    {
        var i = Instance([Sec(1, 3), Sec(2, 2)]);
        var r = Eval(i, P(1, 1, 1, 1, null), P(2, 1, 2, 2, null));
        Assert.Equal(["HC-021", "HC-023"], HardIds(r));
        Assert.True(Eval(i, P(1, 1, 1, 3, null), P(2, 1, 2, 1, null)).IsFeasible);
    }

    [Fact]
    public void HC_024_needs_one_clash_free_choice_not_all_pairs_free()
    {
        // Course A has two sections, course B one. A1 overlaps B1, A2 does not → a clash-free choice exists.
        var clash = new[] { Group("2022-CS-Y2", [1, 2]) };
        var i = Instance([Sec(1, 1), Sec(2, 1), Sec(3, 2)], clash: clash);
        Assert.DoesNotContain("HC-024", HardIds(Eval(i, P(1, 1, 1, 1, null), P(2, 2, 1, 1, null), P(3, 1, 1, 3, null))));
        // Both A sections overlap B1 → no choice.
        Assert.Contains("HC-024", HardIds(Eval(i, P(1, 1, 1, 1, null), P(2, 1, 1, 2, null), P(3, 1, 1, 3, null))));
    }

    [Fact]
    public void HC_024_online_sections_block_their_clash_groups()
    {
        var clash = new[] { Group("g", [1, 5]) };
        var i = Instance([Sec(1, 1), Sec(2, 5)], clash: clash);
        Assert.Contains("HC-024", HardIds(Eval(i, P(1, 1, 3, 1, null), P(2, 1, 3, null, null))));
    }

    [Fact]
    public void Soft_goals_score_units_times_template_weight()
    {
        var pref = new PreferenceInfo(new HashSet<int> { 1, 2 }, OkWithSaturday: false, PreferencePriority.Time);
        var i = Instance([Sec(1, 1), Sec(2, 2, size: 22)],
            [Teacher(1, ticked: [1], pref: pref, min: 2), Teacher(2, min: 2)]);
        // Section 1: SAT/TUE slot 6 in a 30-seat hall: not preferred, Saturday, overflow, 6 empty seats.
        // Section 2: by T1, not ticked, preferred slot 2, 35-seat hall: 13 empty seats (> 10). T2 has no section.
        var r = Eval(i, P(1, 3, 6, 1, 1), P(2, 1, 2, 3, 1));
        var s = r.SoftScores.ToDictionary(x => x.RuleId, x => x.Penalty);
        Assert.Equal(1000, s["SC-001"]);
        Assert.Equal(100, s["SC-002"]);
        Assert.Equal(500, s["SC-004"]);
        Assert.Equal(10, s["SC-009"]);                // only section 2 has more than 10 empty seats (D-47)
        Assert.Equal(200, s["SC-014"]);
        Assert.Equal(2 * 2000, s["SC-022"]);   // T2 misses 2; T1 has 2
        Assert.Equal(2 * 60, s["SC-011"]);            // same rank: loads 2 and 0
        Assert.Equal(1000 + 100 + 500 + 10 + 200 + 4000 + 120, r.SoftPenalty);
    }

    [Fact]
    public void Disabled_soft_rule_is_not_scored()
    {
        var rules = new Dictionary<string, RuleConfig>(Weights) { ["SC-014"] = new(false, 200) };
        var r = Eval(Instance([Sec(1, 1)], rules: rules), P(1, 1, 6, 1, 1));
        Assert.DoesNotContain(r.SoftScores, x => x.RuleId == "SC-014");
    }

    [Fact]
    public void SC_003_course_priority_swaps_SC_001_and_SC_004_weights()
    {
        var course = new PreferenceInfo(new HashSet<int> { 1 }, true, PreferencePriority.Course);
        var i = Instance([Sec(1, 1)], [Teacher(1, ticked: [2], pref: course)]);
        var r = Eval(i, P(1, 1, 3, 1, 1));            // slot 3 not preferred, course 1 not ticked
        Assert.Equal(500, Penalty(r, "SC-001"));
        Assert.Equal(1000, Penalty(r, "SC-004"));
    }

    /// <summary>A template that switches one of the two goals off: the other one still takes the swapped weight.</summary>
    [Fact]
    public void SC_003_swap_uses_the_weight_of_a_goal_that_is_off()
    {
        var course = new PreferenceInfo(new HashSet<int> { 1 }, true, PreferencePriority.Course);
        var rules = new Dictionary<string, RuleConfig>(Weights) { ["SC-004"] = new(false, 500) };
        var r = Eval(Instance([Sec(1, 1)], [Teacher(1, ticked: [2], pref: course)], rules: rules), P(1, 1, 3, 1, 1));
        Assert.Equal((500, 0), (Penalty(r, "SC-001"), Penalty(r, "SC-004")));
    }

    [Fact]
    public void SC_018_counts_final_year_required_pairs_that_always_clash()
    {
        var clash = new[] { Group("2022-CS-Y4", [1, 2], year: 4) };
        var i = Instance([Sec(1, 1), Sec(2, 2)], clash: clash);
        Assert.Equal(400, Penalty(Eval(i, P(1, 1, 1, 1, null), P(2, 1, 1, 3, null)), "SC-018"));
        Assert.Equal(0, Penalty(Eval(i, P(1, 1, 1, 1, null), P(2, 1, 2, 3, null)), "SC-018"));
        var notFinal = Instance([Sec(1, 1), Sec(2, 2)], clash: [Group("2022-CS-Y3", [1, 2], year: 3)]);
        Assert.Equal(0, Penalty(Eval(notFinal, P(1, 1, 1, 1, null), P(2, 1, 1, 3, null)), "SC-018"));
    }

    [Fact]
    public void SC_019_one_unit_when_no_clash_free_choice_fits_two_day_pairs()
    {
        var i = Instance([Sec(1, 1), Sec(2, 2), Sec(3, 3)], clash: [Group("g", [1, 2, 3])]);
        Assert.Equal(300, Penalty(Eval(i, P(1, 1, 1, 1, null), P(2, 2, 1, 3, null), P(3, 3, 1, 2, null)), "SC-019"));
        Assert.Equal(0, Penalty(Eval(i, P(1, 1, 1, 1, null), P(2, 2, 1, 3, null), P(3, 1, 2, 2, null)), "SC-019"));
    }

    [Fact]
    public void SC_020_sections_of_one_course_beyond_the_second()
    {
        var i = Instance([Sec(1, 1), Sec(2, 1), Sec(3, 1), Sec(4, 1)], [Teacher(1, maxSections: 5)]);
        var r = Eval(i, P(1, 1, 1, 1, 1), P(2, 1, 2, 1, 1), P(3, 1, 3, 1, 1), P(4, 1, 4, 1, 1));
        Assert.Equal(2 * 40, Penalty(r, "SC-020"));
    }

    [Fact]
    public void SC_023_online_in_last_slot_and_exempt_from_SC_014()
    {
        var i = Instance([Sec(1, 5)]);
        Assert.Equal(20, Penalty(Eval(i, P(1, 1, 3, null, null)), "SC-023"));
        var last = Eval(i, P(1, 1, 6, null, null));
        Assert.Equal(0, Penalty(last, "SC-023"));
        Assert.Equal(0, Penalty(last, "SC-014"));
    }

    /// <summary>§19.1: A3 and A4 measure the timetable, so a template that switches SC-001 or SC-002 off can't hide a breach.</summary>
    [Fact]
    public void A3_and_A4_are_counted_even_when_the_template_switches_the_goals_off()
    {
        var pref = new PreferenceInfo(new HashSet<int> { 1 }, OkWithSaturday: false, PreferencePriority.Time);
        var on = Instance([Sec(1, 1), Sec(2, 1)], [Teacher(1, pref: pref)]);
        var off = on with { Rules = new Dictionary<string, RuleConfig>(Weights) { ["SC-001"] = new(false, 1000), ["SC-002"] = new(false, 100) } };
        var timetable = new Timetable([P(1, 3, 2, 1, 1), P(2, 1, 1, 1, 1)]);   // section 1: Saturday, slot not preferred

        var scored = AcceptanceMeasures.From(on, timetable, Evaluator.Default().Evaluate(on, timetable));
        var notScored = AcceptanceMeasures.From(off, timetable, Evaluator.Default().Evaluate(off, timetable));

        Assert.Equal((2, 1, 1), (scored.SectionsWithPreference, scored.SectionsInPreferredSlot, scored.SaturdayBreaches));
        Assert.Equal((2, 1, 1), (notScored.SectionsWithPreference, notScored.SectionsInPreferredSlot, notScored.SaturdayBreaches));
        Assert.True(notScored.SoftPenalty < scored.SoftPenalty);
    }
}
