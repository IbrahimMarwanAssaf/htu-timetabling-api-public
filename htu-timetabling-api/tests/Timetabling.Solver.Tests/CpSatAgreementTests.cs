using Timetabling.Domain;
using Timetabling.Solver.CpSat;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Genetic;
using Timetabling.Solver.Model;
using D = Timetabling.Domain.TeachingDays;

namespace Timetabling.Solver.Tests;

/// <summary>
/// CP-SAT and the shared evaluator agree (add-constraint skill, NFR-006): on random small instances solved to
/// optimality, the evaluator finds no hard violation and its soft penalty equals the CP-SAT objective minus the
/// unassigned-section penalty.
/// </summary>
public class CpSatAgreementTests
{
    private static readonly Dictionary<string, RuleConfig> Weights = new()
    {
        ["SC-001"] = new(true, 1000), ["SC-002"] = new(true, 100), ["SC-004"] = new(true, 500), ["SC-009"] = new(true, 10),
        ["SC-011"] = new(true, 60), ["SC-014"] = new(true, 200), ["SC-018"] = new(true, 400), ["SC-019"] = new(true, 300),
        ["SC-020"] = new(true, 40), ["SC-022"] = new(true, 2000), ["SC-023"] = new(true, 20), ["SC-021"] = new(false, 50),
    };

    internal static ProblemInstance Random(int seed)
    {
        var rnd = new Random(seed);
        PatternInfo[] patterns = [new(1, "SUN/WED", D.Sun | D.Wed, true), new(2, "MON/THU", D.Mon | D.Thu, true), new(3, "SAT/TUE", D.Sat | D.Tue, true)];
        HallInfo[] halls = [new(1, "PC30", 30, true), new(2, "R27", 27, false), new(3, "IJC35", 35, true), new(4, "R30", 30, false)];
        CourseInfo[] courses =
        [
            new(1, "A", 24, false, false, 1, new HashSet<int>()),
            new(2, "B", 22, true, false, 1, new HashSet<int>()),
            new(3, "FoC", 24, true, false, 1, new HashSet<int> { 3 }),
            new(4, "Game", 24, false, false, 2, new HashSet<int>()),
            new(5, "CRP", 22, false, true, 1, new HashSet<int>()),
        ];
        var sections = new List<SectionInfo>();
        var id = 1;
        foreach (var c in courses)
            for (var n = 1; n <= (c.Id == 3 ? 3 : rnd.Next(1, 3)); n++)
                sections.Add(new SectionInfo(id++, c.Id, n, c.SectionLimit - rnd.Next(0, 6), 0));
        var ranks = new[] { Rank.Lecturer, Rank.Lecturer, Rank.AssistantProfessor, Rank.AssistantProfessor };
        var instructors = Enumerable.Range(1, 4).Select(i =>
        {
            var eligible = courses.Where(_ => rnd.NextDouble() < 0.7).Select(c => c.Id).ToHashSet();
            var ticked = eligible.Where(_ => rnd.NextDouble() < 0.6).ToHashSet();
            var pref = rnd.NextDouble() < 0.8
                ? new PreferenceInfo(Enumerable.Range(1, 6).Where(_ => rnd.NextDouble() < 0.5).ToHashSet(), rnd.NextDouble() < 0.5,
                    rnd.NextDouble() < 0.5 ? PreferencePriority.Time : PreferencePriority.Course)
                : null;
            var unavailable = rnd.NextDouble() < 0.3 ? new HashSet<(D, int)> { (D.Sun, rnd.Next(1, 7)) } : new HashSet<(D, int)>();
            return new InstructorInfo(i, $"T{i}", ranks[i - 1], rnd.Next(2, 5), 2, 2, ticked, eligible, pref, unavailable);
        }).ToList();
        ClashGroupInfo[] clash =
        [
            new(1, "Y1", 1, [1, 2, 3], new HashSet<int> { 1, 2, 3 }),
            new(2, "Y4", 4, [1, 4, 5], new HashSet<int> { 1, 4 }),
        ];
        return new ProblemInstance(TermKind.Fall, 6, patterns, halls, courses, sections, instructors, clash, Weights);
    }

    /// <summary>
    /// FR-015, D-83: a day pattern the administrator added, which shares a day with two others, and another overflow slot.
    /// The first patterns are not allowed, so the new one is really used; CP-SAT, the GA and the evaluator still agree.
    /// </summary>
    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    [InlineData(3, 6)]
    public async Task An_added_day_pattern_and_another_overflow_slot_count_the_same_everywhere(int seed, int overflow)
    {
        var random = Random(seed);
        var instance = random with
        {
            Patterns = [random.Patterns[0] with { Allowed = false }, random.Patterns[1] with { Allowed = false }, random.Patterns[2], new(9, "MON/WED", D.Mon | D.Wed, true), new(10, "SUN/MON", D.Sun | D.Mon, true)],
            OverflowSlot = overflow,
        };
        var exact = await new CpSatScheduler().SolveAsync(instance, new SolveOptions(TimeLimitSeconds: 60, Workers: 8, Seed: 1), null, CancellationToken.None);
        Assert.Equal(SolveStatus.Optimal, exact.Status);
        Assert.Contains(exact.Timetable!.Placements, p => p.PatternId >= 9);
        var best = Evaluator.Default().Evaluate(instance, exact.Timetable);
        Assert.True(best.IsFeasible, string.Join("; ", best.HardViolations.Select(v => $"{v.RuleId} {v.Message}")));
        Assert.Equal(exact.Objective, best.SoftPenalty + CpSatScheduler.UnassignedPenalty * best.UnassignedSectionIds.Count);

        var genetic = await new GeneticScheduler().SolveAsync(instance, new SolveOptions(TimeLimitSeconds: 5, Workers: 4, Seed: 1), null, CancellationToken.None);
        var found = Evaluator.Default().Evaluate(instance, genetic.Timetable!);
        Assert.True(found.IsFeasible, string.Join("; ", found.HardViolations.Select(v => $"{v.RuleId} {v.Message}")));
        Assert.True(found.SoftPenalty + CpSatScheduler.UnassignedPenalty * found.UnassignedSectionIds.Count >= exact.Objective);
    }

    /// <summary>SC-014, D-66: one unit when the overflow slot is one of the section's slots; slots after it don't count.</summary>
    [Fact]
    public void Only_the_overflow_slot_itself_is_penalised()
    {
        var inst = Random(1) with { OverflowSlot = 3 };
        Assert.True(AvoidOverflow.UsesOverflow(inst, 3, 3, null));
        Assert.True(AvoidOverflow.UsesOverflow(inst, 2, 3, null));
        Assert.True(AvoidOverflow.UsesOverflow(inst, 5, 6, 3));
        Assert.False(AvoidOverflow.UsesOverflow(inst, 4, 5, null));
        Assert.False(AvoidOverflow.UsesOverflow(inst, 1, 2, 6));
        // With slot 6, as before D-83, also for a block that starts there and doesn't fit (HC-013).
        Assert.True(AvoidOverflow.UsesOverflow(Random(1), 6, 7, null));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task Evaluator_scores_the_CP_SAT_optimum_exactly(int seed)
    {
        var instance = Random(seed);
        var result = await new CpSatScheduler().SolveAsync(instance, new SolveOptions(TimeLimitSeconds: 60, Workers: 8, Seed: 1), null, CancellationToken.None);

        Assert.Equal(SolveStatus.Optimal, result.Status);
        var eval = Evaluator.Default().Evaluate(instance, result.Timetable!);
        Assert.True(eval.IsFeasible, string.Join("; ", eval.HardViolations.Select(v => $"{v.RuleId} {v.Message}")));
        Assert.Equal(result.Objective - CpSatScheduler.UnassignedPenalty * eval.UnassignedSectionIds.Count, eval.SoftPenalty);
    }

    /// <summary>SC-003 with exactly one of SC-001 and SC-004 switched off: both still count the same (NFR-006).</summary>
    [Theory]
    [InlineData("SC-001", 1)]
    [InlineData("SC-001", 2)]
    [InlineData("SC-001", 3)]
    [InlineData("SC-004", 1)]
    [InlineData("SC-004", 2)]
    [InlineData("SC-004", 3)]
    public async Task The_priority_swap_agrees_when_one_goal_is_off(string off, int seed)
    {
        var random = Random(seed);
        var instance = random with
        {
            Rules = new Dictionary<string, RuleConfig>(random.Rules) { [off] = random.Rules[off] with { Enabled = false } },
            Instructors = random.Instructors.Select(i => i with
            {
                Preference = new PreferenceInfo(new HashSet<int> { i.Id }, true, PreferencePriority.Course),
                TickedCourseIds = new HashSet<int>(),   // nobody ticked anything, so SC-004 can't be avoided
            }).ToList(),
        };
        foreach (var result in new[]
        {
            await new CpSatScheduler().SolveAsync(instance, new SolveOptions(60, 8, 1), null, CancellationToken.None),
            await new GeneticScheduler().SolveAsync(instance, new SolveOptions(60, 4, 1) { MaxGenerations = 100 }, null, CancellationToken.None),
        })
        {
            var eval = Evaluator.Default().Evaluate(instance, result.Timetable!);
            Assert.True(eval.SoftScores.Single(s => s.RuleId is "SC-001" or "SC-004").Units > 0, "the case must really contain the goal");
            Assert.Equal(result.Objective - CpSatScheduler.UnassignedPenalty * eval.UnassignedSectionIds.Count, eval.SoftPenalty);
        }
    }

    [Fact]
    public async Task Unassigned_when_nobody_is_eligible_is_reported_not_infeasible()
    {
        var i = Random(7);
        var noOne = i with { Instructors = i.Instructors.Select(t => t with { EligibleCourseIds = t.EligibleCourseIds.Where(c => c != 2).ToHashSet() }).ToList() };
        var r = await new CpSatScheduler().SolveAsync(noOne, new SolveOptions(30, 8, 1), null, CancellationToken.None);
        var eval = Evaluator.Default().Evaluate(noOne, r.Timetable!);
        Assert.True(eval.IsFeasible);
        Assert.Equal(noOne.Sections.Count(s => s.CourseId == 2), eval.UnassignedSectionIds.Intersect(noOne.Sections.Where(s => s.CourseId == 2).Select(s => s.Id)).Count());
    }

    /// <summary>A6, NFR-002: a full run keeps 6 s free for stopping; runs up to 200 s keep the 2 s they always had.</summary>
    [Theory]
    [InlineData(600, 6.0)]
    [InlineData(200, 2.0)]
    [InlineData(30, 2.0)]
    public void A_run_keeps_time_free_to_stop_within_its_limit(int limit, double margin) =>
        Assert.Equal(margin, CpSatScheduler.StopMargin(limit));
}
