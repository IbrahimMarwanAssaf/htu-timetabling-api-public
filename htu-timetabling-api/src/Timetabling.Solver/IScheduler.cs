using Timetabling.Solver.Model;

namespace Timetabling.Solver;

/// <summary>Options of one optimisation run (FR-060, D-36).</summary>
public sealed record SolveOptions(int TimeLimitSeconds = 600, int Workers = 8, int Seed = 1)
{
    /// <summary>Optional starting timetable, e.g. the manual draft (cp-sat-timetabling skill: hints).</summary>
    public Timetable? Hint { get; init; }

    /// <summary>
    /// Optional limit for the GA in generations instead of seconds (NFR-010, RPT-009). When set, the GA ignores
    /// <see cref="TimeLimitSeconds"/> and stops after exactly this many generations, so the same snapshot, seed and
    /// limit give the same timetable on any machine and with any number of workers. CP-SAT ignores it.
    /// </summary>
    public int? MaxGenerations { get; init; }
}

public enum SolveStatus { Optimal = 1, Feasible = 2, Infeasible = 3, NoSolution = 4, ModelInvalid = 5 }

/// <summary>Progress of a running solve: objective, bound, gap and ETA (FR-060).</summary>
public sealed record SolveProgress(double ElapsedSeconds, long Objective, long Bound, int SolutionsFound, double EtaSeconds);

/// <summary>
/// Result of a run. <see cref="Objective"/> includes the unassigned-section penalty (FR-058).
/// <see cref="FirstFeasibleSeconds"/> is the time to feasible (RPT-009): seconds from the solver's start, model building
/// included like <see cref="WallSeconds"/> (NFR-002), to its first timetable without hard violations; null when it found none.
/// </summary>
public sealed record SolveResult(SolveStatus Status, Timetable? Timetable, long Objective, long Bound, double WallSeconds, string Engine,
    double? FirstFeasibleSeconds = null);

/// <summary>Common interface of CP-SAT and the genetic algorithm (D-36). Both are scored by the shared evaluator.</summary>
public interface IScheduler
{
    Task<SolveResult> SolveAsync(ProblemInstance instance, SolveOptions options, IProgress<SolveProgress>? progress, CancellationToken ct);
}
