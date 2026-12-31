using Timetabling.Solver.CpSat;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Genetic;
using Timetabling.Solver.Model;

namespace Timetabling.Solver.Tests;

/// <summary>The GA (D-36) on small random instances: feasible, scored by the evaluator, reproducible, near CP-SAT.</summary>
public class GeneticSchedulerTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Reaches_a_feasible_timetable_scored_by_the_evaluator(int seed)
    {
        var instance = CpSatAgreementTests.Random(seed);
        var ga = await new GeneticScheduler().SolveAsync(instance, new SolveOptions(TimeLimitSeconds: 8, Workers: 4, Seed: 7), null, CancellationToken.None);
        var eval = Evaluator.Default().Evaluate(instance, ga.Timetable!);

        Assert.True(eval.IsFeasible, string.Join("; ", eval.HardViolations.Select(v => $"{v.RuleId} {v.Message}")));
        // The GA's fitness is the evaluator's verdict (NFR-006).
        Assert.Equal(ga.Objective, CpSatScheduler.UnassignedPenalty * eval.UnassignedSectionIds.Count + eval.SoftPenalty);

        // Close to the CP-SAT optimum on a tiny instance: no worse in hard terms and unassigned sections.
        var cp = await new CpSatScheduler().SolveAsync(instance, new SolveOptions(30, 8, 1), null, CancellationToken.None);
        Assert.True(ga.Objective / CpSatScheduler.UnassignedPenalty <= cp.Objective / CpSatScheduler.UnassignedPenalty,
            $"GA {ga.Objective} vs CP-SAT {cp.Objective}");
    }

    [Fact]
    public async Task Cancellation_returns_the_best_so_far()
    {
        var instance = CpSatAgreementTests.Random(4);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var r = await new GeneticScheduler().SolveAsync(instance, new SolveOptions(60, 2, 3), null, cts.Token);
        Assert.NotNull(r.Timetable);
        Assert.True(r.WallSeconds < 10);
    }

    /// <summary>NFR-010: with a generation limit the run depends only on snapshot, seed and limit.</summary>
    [Theory]
    [InlineData(1, 11)]
    [InlineData(5, 12)]
    public async Task Same_seed_and_generation_limit_give_the_same_timetable_with_any_number_of_workers(int problem, int seed)
    {
        var instance = CpSatAgreementTests.Random(problem);
        // 1 s would stop a time-limited run long before 200 generations on a slow machine; it must not matter here.
        // Past the stagnation limit (150), so the diversity restart is covered too.
        Task<SolveResult> Run(int workers) => new GeneticScheduler().SolveAsync(instance,
            new SolveOptions(TimeLimitSeconds: 1, Workers: workers, Seed: seed) { MaxGenerations = 200 }, null, CancellationToken.None);

        var first = await Run(1);
        foreach (var workers in new[] { 1, 3, 8 })
        {
            var again = await Run(workers);
            Assert.Equal(first.Objective, again.Objective);
            Assert.Equal(first.Timetable!.Placements, again.Timetable!.Placements);
            Assert.Equal(first.Engine, again.Engine);   // same generations and evaluations
        }
        Assert.Contains("generations 200,", first.Engine);
    }

    /// <summary>
    /// Property test of the local-search moves: from a timetable without clashes, every proposed move keeps halls and
    /// instructors free (HC-001, HC-002), available (HC-006), within the rank limits (HC-010) and locks fixed (HC-014).
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(6)]
    public async Task Proposed_moves_never_create_a_clash_or_change_a_lock(int seed)
    {
        var instance = CpSatAgreementTests.Random(seed);
        var start = (await new CpSatScheduler().SolveAsync(instance, new SolveOptions(30, 8, 1), null, CancellationToken.None)).Timetable!;
        var locked = start.Placements[0];
        instance = instance with
        {
            Locks = new Dictionary<int, SectionLock>
            {
                [locked.SectionId] = new(locked.SectionId, true, true, true, locked.PatternId, locked.StartSlot, locked.HallId, locked.InstructorId),
            },
        };
        var domains = Domains.Build(instance);
        var placed = start.Placements.ToDictionary(p => p.SectionId);
        var t = domains.Select(d => d.Times.ToList().IndexOf((placed[d.Section.Id].PatternId, placed[d.Section.Id].StartSlot))).ToArray();
        var h = domains.Select(d => d.Halls.ToList().IndexOf(placed[d.Section.Id].HallId)).ToArray();
        var i = domains.Select(d => d.Instructors.ToList().IndexOf(placed[d.Section.Id].InstructorId)).ToArray();
        var proposer = new MoveProposer(instance, domains);
        var rnd = new Random(seed);
        string[] kept = ["HC-001", "HC-002", "HC-006", "HC-010", "HC-014"];

        var moves = 0;
        for (var n = 0; n < 400; n++)
        {
            int[] before = [.. t, .. h, .. i];
            var moved = proposer.Propose(t, h, i, rnd.Next(domains.Length), rnd);
            Assert.Equal(moved, !before.SequenceEqual([.. t, .. h, .. i]));   // "no move" leaves everything as it was
            if (!moved) continue;
            moves++;
            var now = new Timetable(domains.Select((d, k) =>
                new Placement(d.Section.Id, d.Times[t[k]].PatternId, d.Times[t[k]].Start, d.Halls[h[k]], d.Instructors[i[k]])).ToList());
            Assert.DoesNotContain(Evaluator.Default().Evaluate(instance, now).HardViolations, v => kept.Contains(v.RuleId));
        }
        Assert.True(moves > 100, $"only {moves} moves");
    }
}
