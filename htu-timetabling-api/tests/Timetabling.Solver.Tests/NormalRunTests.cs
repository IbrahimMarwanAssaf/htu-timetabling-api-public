using System.Security.Cryptography;
using System.Text;
using Timetabling.Solver.CpSat;
using Timetabling.Solver.Genetic;

namespace Timetabling.Solver.Tests;

/// <summary>
/// SC-013 applies only to 'Re-optimise from this version' (D-59): normal runs give exactly the result they gave before
/// the rule existed. The expected values were recorded on commit 5f8fd80, before SC-013 was built. If the GA, the
/// CP-SAT model or OR-Tools is changed on purpose later, record them again.
/// </summary>
public class NormalRunTests
{
    internal static string Hash(SolveResult r) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join('|', r.Timetable!.Placements.Select(p => $"{p.SectionId},{p.PatternId},{p.StartSlot},{p.HallId},{p.InstructorId}")))))[..16];

    [Theory]
    [InlineData(1, 1004140, "5b15fcf0db947b3a")]
    [InlineData(2, 2110, "a79c7ca1c74a6463")]
    [InlineData(3, 1050, "328ec85a7d2e5986")]
    public async Task GA_gives_the_recorded_timetable(int problem, long objective, string timetable)
    {
        var r = await new GeneticScheduler().SolveAsync(CpSatAgreementTests.Random(problem),
            new SolveOptions(60, 4, 5) { MaxGenerations = 200 }, null, CancellationToken.None);
        Assert.Equal((objective, timetable), (r.Objective, Hash(r)));
    }

    /// <summary>One worker, because CP-SAT is only repeatable without parallel search.</summary>
    [Theory]
    [InlineData(1, 1004140, "30d20972efef1b0b")]
    [InlineData(2, 2110, "b1fe3a307e4d4d35")]
    [InlineData(3, 1050, "7d4f00899916c541")]
    public async Task CP_SAT_gives_the_recorded_timetable(int problem, long objective, string timetable)
    {
        var r = await new CpSatScheduler().SolveAsync(CpSatAgreementTests.Random(problem), new SolveOptions(120, 1, 5), null, CancellationToken.None);
        Assert.Equal(SolveStatus.Optimal, r.Status);
        Assert.Equal((objective, timetable), (r.Objective, Hash(r)));
    }
}
