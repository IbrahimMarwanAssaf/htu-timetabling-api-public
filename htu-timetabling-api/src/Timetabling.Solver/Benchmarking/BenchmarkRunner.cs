using System.Diagnostics;
using Timetabling.Solver.CpSat;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Genetic;
using Timetabling.Solver.Model;

namespace Timetabling.Solver.Benchmarking;

/// <summary>The seeds one solver runs with; CP-SAT and the GA may differ (D-58: 5 and 10).</summary>
public sealed record SolverSeeds(string Solver, IReadOnlyList<int> Seeds);

/// <summary>
/// One benchmark run (RPT-009). <see cref="Measures"/> comes from the shared evaluator and is null when the solver
/// returned no timetable: such a run is reported as "n/a", never as zero. <see cref="Commit"/> and
/// <see cref="FinishedAt"/> belong to the run, because a resumed benchmark may span several days (NFR-010).
/// </summary>
public sealed record BenchmarkRun(
    string Solver, int Seed, SolveStatus Status, string Engine, double WallSeconds, double? SecondsToFeasible,
    AcceptanceMeasures? Measures, IReadOnlyList<int> UnassignedSectionIds, string Commit, DateTimeOffset FinishedAt)
{
    public bool IsFeasible => Measures is { HardTotal: 0 };

    /// <summary>Both solvers' goal (FR-058): no hard violation first, then fewest unassigned sections, then soft penalty.</summary>
    public (int Hard, int Unassigned, long Soft) Rank =>
        Measures is { } m ? (m.HardTotal, m.Unassigned, m.SoftPenalty) : (int.MaxValue, int.MaxValue, long.MaxValue);
}

/// <summary>
/// Runs CP-SAT and the GA for their seeds on one immutable snapshot with the same limit (D-35, D-58, RPT-009, RPT-011,
/// NFR-006). Solvers alternate, so an interrupted benchmark still holds complete pairs.
/// </summary>
public static class BenchmarkRunner
{
    public const string CpSat = "CP-SAT", Ga = "GA";

    /// <summary>First seed of every solver, then the second of every solver, and so on.</summary>
    public static IEnumerable<(string Solver, int Seed)> Order(IReadOnlyList<SolverSeeds> plan) =>
        from n in Enumerable.Range(0, plan.Max(p => p.Seeds.Count))
        from p in plan
        where n < p.Seeds.Count
        select (p.Solver, p.Seeds[n]);

    /// <param name="earlier">Finished runs of an interrupted benchmark with the same settings: kept, not repeated.</param>
    /// <param name="onRun">Called after every new run with all runs so far, e.g. to write the report and save a version.</param>
    /// <returns>All finished runs. A run interrupted by <paramref name="ct"/> is left out: it had less time.</returns>
    public static async Task<IReadOnlyList<BenchmarkRun>> RunAsync(
        ProblemInstance instance, SolveOptions options, IReadOnlyList<SolverSeeds> plan, IReadOnlyList<BenchmarkRun> earlier, string commit,
        Func<string, IScheduler> create, Func<BenchmarkRun, SolveResult, IReadOnlyList<BenchmarkRun>, Task> onRun, CancellationToken ct)
    {
        var runs = earlier.ToList();
        foreach (var (solver, seed) in Order(plan))
        {
            if (runs.Any(r => r.Solver == solver && r.Seed == seed)) continue;
            if (ct.IsCancellationRequested) return runs;
            var watch = new FeasibleWatch(solver);
            var result = await create(solver).SolveAsync(instance, options with { Seed = seed }, watch, ct);
            if (ct.IsCancellationRequested) return runs;
            var run = Score(instance, solver, seed, result, watch.SecondsToFeasible, commit);
            runs.Add(run);
            await onRun(run, result, runs);
        }
        return runs;
    }

    public static IScheduler DefaultScheduler(string solver) => solver switch
    {
        CpSat => new CpSatScheduler(),
        Ga => new GeneticScheduler(),
        _ => throw new ArgumentOutOfRangeException(nameof(solver), solver, null),
    };

    /// <summary>Scores a result with the shared evaluator only (NFR-006); the solver's own objective is not used.</summary>
    private static BenchmarkRun Score(
        ProblemInstance instance, string solver, int seed, SolveResult result, double? secondsToFeasible, string commit)
    {
        var now = DateTimeOffset.Now;
        if (result.Timetable is null)
            return new BenchmarkRun(solver, seed, result.Status, result.Engine, result.WallSeconds, null, null, [], commit, now);
        var evaluation = Evaluator.Default().Evaluate(instance, result.Timetable);
        return new BenchmarkRun(solver, seed, result.Status, result.Engine, result.WallSeconds,
            evaluation.IsFeasible ? secondsToFeasible : null,
            AcceptanceMeasures.From(instance, result.Timetable, evaluation), evaluation.UnassignedSectionIds, commit, now);
    }

    /// <summary>
    /// Time to the first timetable without hard violations (RPT-009), model building included. Every CP-SAT solution
    /// satisfies the hard rules; the GA's does when its fitness holds no hard penalty.
    /// </summary>
    private sealed class FeasibleWatch(string solver) : IProgress<SolveProgress>
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        public double? SecondsToFeasible { get; private set; }
        public void Report(SolveProgress p)
        {
            if (SecondsToFeasible is null && (solver == CpSat || p.Objective < GeneticScheduler.HardPenalty))
                SecondsToFeasible = _clock.Elapsed.TotalSeconds;
        }
    }
}
