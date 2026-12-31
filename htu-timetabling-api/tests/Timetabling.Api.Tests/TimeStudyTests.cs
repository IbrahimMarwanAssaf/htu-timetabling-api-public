using Timetabling.Solver.Model;
using Timetabling.Solver;

namespace Timetabling.Api.Tests;

/// <summary>RPT-009: what is noted at 100, 200, … seconds of one long run.</summary>
public class TimeStudyTests
{
    private static readonly Timetable Some = new([]);

    [Fact]
    public void Each_point_takes_only_what_was_known_by_then()
    {
        var trace = new List<(double, long, long)> { (120, 3_004_000, 10), (190, 5_000, 20), (320, 4_500, 30) };
        var result = new SolveResult(SolveStatus.Feasible, Some, 4_400, 40, 398, "CP-SAT");
        var at = TimeStudyCommand.At("CP-SAT", 1, [100, 150, 200, 300, 400], 400, trace, result);
        Assert.Equal([null, 4_000L, 5_000, 5_000, 4_400], at.Select(s => s.Soft));
        Assert.Equal([null, 3, 0, 0, 0], at.Select(s => s.Unassigned));
        Assert.Equal([null, 10L, 20, 20, 40], at.Select(s => s.Bound));
        Assert.Equal(at, TimeStudyCommand.Read(TimeStudyCommand.Csv(at).Split('\n')));   // a restart reads its own file
    }

    [Fact]
    public void A_hard_violation_is_not_a_valid_timetable()
    {
        var at = TimeStudyCommand.At("GA", 1, [10], 100, [(5, 21_000_300, 0)], new SolveResult(SolveStatus.Feasible, Some, 300, 0, 98, "GA"));
        Assert.Equal((2, 1, 300L, null), (at[0].Hard, at[0].Unassigned, at[0].Soft, at[0].Bound));
        var a = TimeStudyCommand.Parse(["T", "D", "100", "--seeds", "1", "--points", "10"])!;
        Assert.Contains("| 10 | 0/0 | n/a | 0/1 | n/a |", TimeStudyCommand.Report(a, 5, true, at));
    }

    [Fact]
    public void Arguments_are_checked()
    {
        Assert.Equal([100, 200, 250], TimeStudyCommand.Parse(["T", "D", "250", "--seeds", "1,2"])!.Points);
        Assert.Null(TimeStudyCommand.Parse(["T", "D", "250"]));
        Assert.Null(TimeStudyCommand.Parse(["T", "D", "250", "--seeds", "1,1"]));
        Assert.Null(TimeStudyCommand.Parse(["T", "D", "250", "--seeds", "1", "--points", "300"]));
        Assert.Null(TimeStudyCommand.Parse(["T", "D", "9999", "--seeds", "1"]));
    }
}
