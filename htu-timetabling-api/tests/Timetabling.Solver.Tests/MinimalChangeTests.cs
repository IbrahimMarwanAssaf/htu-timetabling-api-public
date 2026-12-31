using Timetabling.Solver.CpSat;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Genetic;
using Timetabling.Solver.Model;

namespace Timetabling.Solver.Tests;

/// <summary>
/// SC-013 minimal change (D-59, FR-034; add-constraint skill): what counts as a change, the weight per run, and the
/// evaluator, CP-SAT and the GA all counting it the same way.
/// </summary>
public class MinimalChangeTests
{
    private static readonly Placement Start = new(1, PatternId: 1, StartSlot: 2, HallId: 1, InstructorId: 1);

    private static (ChangeCounts Counts, SoftScore? Score) Score(Placement start, Placement now, int weight = 500)
    {
        var inst = CpSatAgreementTests.Random(1).ReoptimisedFrom(new Timetable([start]), weight);
        var r = Evaluator.Default().Evaluate(inst, new Timetable([now]));
        return (ChangeCounts.Between(new Timetable([start]), new Timetable([now]), inst.OnlineSectionIds()), r.SoftScores.SingleOrDefault(s => s.RuleId == "SC-013"));
    }

    public static TheoryData<Placement, Placement, int, int, int> Cases() => new()
    {
        { Start, Start, 0, 0, 0 },
        { Start, Start with { StartSlot = 3 }, 1, 0, 0 },
        { Start, Start with { PatternId = 2 }, 1, 0, 0 },
        { Start, Start with { PatternId = 2, StartSlot = 3 }, 1, 0, 0 },                     // day pair and slot: one change
        { Start, Start with { HallId = 2 }, 0, 1, 0 },
        { Start, Start with { InstructorId = 2 }, 0, 0, 1 },
        { Start, new Placement(1, 3, 5, 4, 3), 1, 1, 1 },
        { Start with { HallId = null }, Start, 0, 0, 0 },                                    // filling something empty is free
        { Start with { InstructorId = null }, Start, 0, 0, 0 },
        { Start with { HallId = null, InstructorId = null }, Start with { HallId = null, InstructorId = null }, 0, 0, 0 },
        { Start, Start with { HallId = null }, 0, 1, 0 },                                    // set before, empty now: a change
        { Start, Start with { InstructorId = null }, 0, 0, 1 },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void SC_013_counts_each_changed_part_once(Placement start, Placement now, int time, int hall, int instructor)
    {
        var (counts, score) = Score(start, now, weight: 700);
        Assert.Equal(new ChangeCounts(time, hall, instructor), counts);
        Assert.Equal(counts.Total, score!.Units);                        // the rule and the split use the same definition
        Assert.Equal(700L * counts.Total, score.Penalty);
    }

    [Fact]
    public void A_section_that_is_not_in_the_starting_version_is_not_a_change()
    {
        var (counts, score) = Score(Start with { SectionId = 2 }, Start);
        Assert.Equal(0, counts.Total);
        Assert.Equal(0, score!.Units);
    }

    /// <summary>D-68: the hall of an online section is ignored, so losing it or getting another one costs nothing; its time still counts.</summary>
    [Fact]
    public void The_hall_of_an_online_section_is_never_a_change()
    {
        var online = CpSatAgreementTests.Random(1).OnlineSectionIds().First();
        var start = Start with { SectionId = online };
        foreach (var hall in new int?[] { null, 2 })
        {
            var (counts, score) = Score(start, start with { HallId = hall });
            Assert.Equal((0, 0), (counts.Total, score!.Units));
        }
        Assert.Equal(new ChangeCounts(1, 0, 0), Score(start, start with { HallId = null, StartSlot = 3 }).Counts);
    }

    [Fact]
    public void Without_a_starting_version_the_rule_does_not_exist()
    {
        var r = Evaluator.Default().Evaluate(CpSatAgreementTests.Random(1), new Timetable([Start]));
        Assert.DoesNotContain(r.SoftScores, s => s.RuleId == "SC-013");
        Assert.DoesNotContain(r.SoftViolations, v => v.RuleId == "SC-013");
    }

    /// <summary>
    /// A starting version that no run can keep completely: the optimum, then one instructor leaves, one section has no
    /// instructor, one has no hall, one is new and one online section had a hall (which is ignored, so it is no change, D-68).
    /// </summary>
    private static async Task<(ProblemInstance Instance, Timetable Start)> DisturbedAsync(int seed)
    {
        var inst = CpSatAgreementTests.Random(seed);
        var best = await new CpSatScheduler().SolveAsync(inst, new SolveOptions(60, 8, 1), null, CancellationToken.None);
        var p = best.Timetable!.Placements.ToList();
        var leaves = p.First(x => x.InstructorId is not null).InstructorId;
        var online = p.FindIndex(x => inst.Courses.Single(c => c.Id == inst.Sections.Single(s => s.Id == x.SectionId).CourseId).IsOnline);
        p[online] = p[online] with { HallId = 1 };
        p[0] = p[0] with { HallId = null };
        p[1] = p[1] with { InstructorId = null };
        p.RemoveAt(2);
        return (inst with { Instructors = inst.Instructors.Where(i => i.Id != leaves).ToList() }, new Timetable(p));
    }

    private static void AssertAgrees(ProblemInstance inst, Timetable start, int weight, SolveResult r)
    {
        var eval = Evaluator.Default().Evaluate(inst, r.Timetable!);
        Assert.True(eval.IsFeasible, string.Join("; ", eval.HardViolations.Select(v => $"{v.RuleId} {v.Message}")));
        Assert.Equal(r.Objective, CpSatScheduler.UnassignedPenalty * eval.UnassignedSectionIds.Count + eval.SoftPenalty);
        Assert.Equal((long)weight * ChangeCounts.Between(start, r.Timetable!, inst.OnlineSectionIds()).Total, eval.SoftScores.Single(s => s.RuleId == "SC-013").Penalty);
    }

    [Theory]
    [InlineData(1, 500)]
    [InlineData(2, 500)]
    [InlineData(3, 500)]
    [InlineData(4, 200)]
    [InlineData(5, 1000)]
    [InlineData(6, 0)]
    public async Task CP_SAT_and_the_GA_agree_with_the_evaluator(int seed, int weight)
    {
        var (instance, start) = await DisturbedAsync(seed);
        var inst = instance.ReoptimisedFrom(start, weight);
        var cp = await new CpSatScheduler().SolveAsync(inst, new SolveOptions(60, 8, 1) { Hint = start }, null, CancellationToken.None);
        Assert.Equal(SolveStatus.Optimal, cp.Status);
        AssertAgrees(inst, start, weight, cp);

        var ga = await new GeneticScheduler().SolveAsync(inst, new SolveOptions(60, 4, 7) { Hint = start, MaxGenerations = 200 }, null, CancellationToken.None);
        AssertAgrees(inst, start, weight, ga);
        Assert.True(ga.Objective >= cp.Objective, $"GA {ga.Objective} is better than the CP-SAT optimum {cp.Objective}");
        Assert.True(ga.Objective / CpSatScheduler.UnassignedPenalty == cp.Objective / CpSatScheduler.UnassignedPenalty);
    }

    /// <summary>HC-014 wins: a value locked to something else than the starting version is a change that must be paid.</summary>
    [Fact]
    public async Task A_lock_against_the_starting_version_counts_as_a_change_in_both_solvers()
    {
        var (instance, start) = await DisturbedAsync(1);
        var p = start.Placements[^1];
        var time = Domains.Build(instance).Single(d => d.Section.Id == p.SectionId).Times.First(t => t != (p.PatternId, p.StartSlot));
        var inst = instance.ReoptimisedFrom(start, 500) with
        {
            Locks = new Dictionary<int, SectionLock> { [p.SectionId] = new(p.SectionId, true, false, false, time.PatternId, time.Start, null, null) },
        };
        foreach (IScheduler solver in new IScheduler[] { new CpSatScheduler(), new GeneticScheduler() })
        {
            var r = await solver.SolveAsync(inst, new SolveOptions(60, 4, 7) { Hint = start, MaxGenerations = 200 }, null, CancellationToken.None);
            AssertAgrees(inst, start, 500, r);
            var now = r.Timetable!.Placements.Single(x => x.SectionId == p.SectionId);
            Assert.Equal((time.PatternId, time.Start), (now.PatternId, now.StartSlot));
        }
    }

    [Fact]
    public async Task A_higher_weight_never_gives_more_changes()
    {
        var (instance, start) = await DisturbedAsync(2);
        var last = int.MaxValue;
        foreach (var weight in new[] { 0, 200, 500, 1000 })
        {
            var r = await new CpSatScheduler().SolveAsync(instance.ReoptimisedFrom(start, weight), new SolveOptions(60, 8, 1) { Hint = start }, null, CancellationToken.None);
            Assert.Equal(SolveStatus.Optimal, r.Status);
            var changes = ChangeCounts.Between(start, r.Timetable!, instance.OnlineSectionIds()).Total;
            Assert.True(changes <= last, $"weight {weight}: {changes} changes, before {last}");
            last = changes;
        }
    }

    /// <summary>NFR-010: a re-optimisation with a generation limit is repeatable like a normal run.</summary>
    [Fact]
    public async Task The_GA_stays_repeatable_when_re_optimising()
    {
        var (instance, start) = await DisturbedAsync(3);
        Task<SolveResult> Run(int workers) => new GeneticScheduler().SolveAsync(instance.ReoptimisedFrom(start, 500),
            new SolveOptions(60, workers, 5) { Hint = start, MaxGenerations = 160 }, null, CancellationToken.None);
        Assert.Equal((await Run(1)).Timetable!.Placements, (await Run(6)).Timetable!.Placements);
    }
}
