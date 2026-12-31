using Timetabling.Solver.CpSat;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Genetic;

namespace Timetabling.Solver.Tests;

/// <summary>
/// Time to feasible (RPT-009) comes from the solvers themselves: both report when they had their first timetable without
/// hard violations, on the clock of the wall time (NFR-002), so it is never later than the end of the run.
/// </summary>
public class TimeToFeasibleTests
{
    public static TheoryData<string> Engines => ["CP-SAT", "GA"];

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task A_feasible_run_reports_when_it_first_was_feasible(string engine)
    {
        var instance = CpSatAgreementTests.Random(1);
        IScheduler solver = engine == "GA" ? new GeneticScheduler() : new CpSatScheduler();
        var r = await solver.SolveAsync(instance, new SolveOptions(TimeLimitSeconds: 4, Workers: 2, Seed: 1), null, CancellationToken.None);

        Assert.True(Evaluator.Default().Evaluate(instance, r.Timetable!).IsFeasible);
        var first = Assert.IsType<double>(r.FirstFeasibleSeconds);
        Assert.InRange(first, 0, r.WallSeconds);
    }

    [Fact]
    public async Task A_run_without_a_timetable_has_no_time_to_feasible()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();   // stopped before the search starts (FR-060)
        var r = await new CpSatScheduler().SolveAsync(CpSatAgreementTests.Random(1), new SolveOptions(4, 2, 1), null, cancelled.Token);
        Assert.Null(r.Timetable);
        Assert.Null(r.FirstFeasibleSeconds);
    }
}
