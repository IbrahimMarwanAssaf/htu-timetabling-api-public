using Timetabling.Domain;
using Timetabling.Solver;
using Timetabling.Solver.CpSat;
using Timetabling.Solver.Genetic;

namespace Timetabling.Api.Runs;

/// <summary>
/// Solver defaults from appsettings.json section <c>Solver</c> (aspnet-core-api skill). The 600 s limit is the
/// benchmark limit of D-34 / NFR-002; the API refuses longer runs.
/// </summary>
public sealed class SolverDefaults
{
    public const string Section = "Solver";
    public const int MaxTimeLimitSeconds = 600;   // NFR-002, D-34

    public int TimeLimitSeconds { get; set; } = MaxTimeLimitSeconds;
    public int Workers { get; set; } = 8;
    public int Seed { get; set; } = 1;
    /// <summary>How often a running run's progress is saved (FR-060; the frontend polls every 2 s).</summary>
    public double ProgressIntervalSeconds { get; set; } = 2;
}

/// <summary>Picks the engine behind <see cref="IScheduler"/> (D-36). Both are scored by the shared evaluator.</summary>
public interface ISchedulerFactory
{
    IScheduler Create(RunEngine engine);
}

public sealed class SchedulerFactory : ISchedulerFactory
{
    public IScheduler Create(RunEngine engine) => engine switch
    {
        RunEngine.CpSat => new CpSatScheduler(),
        RunEngine.Genetic => new GeneticScheduler(),
        _ => throw new ArgumentOutOfRangeException(nameof(engine), engine, null),
    };
}
