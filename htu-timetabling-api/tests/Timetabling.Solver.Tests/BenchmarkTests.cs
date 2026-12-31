using Timetabling.Solver.Benchmarking;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Model;

namespace Timetabling.Solver.Tests;

/// <summary>CP-SAT vs GA over several seeds (RPT-009, RPT-011, §19.1, D-58): run order, resume, statistics, report and CSV.</summary>
public class BenchmarkTests
{
    private const string Cp = BenchmarkRunner.CpSat, Ga = BenchmarkRunner.Ga;
    private static readonly DateTimeOffset Time = new(2026, 12, 15, 14, 30, 0, TimeSpan.FromHours(3));

    private static readonly BenchmarkHeader Header = new("Test term", "Test template", [new(Cp, [1]), new(Ga, [1, 2, 3])],
        600, null, 8, "data1", "code1", 149, [("CP-SAT", "test")], new Dictionary<int, string> { [1] = "A 1", [2] = "A, B 2" });

    private static AcceptanceMeasures Measures(int hard, int unassigned, long soft, int saturday = 3) => new(
        hard == 0 ? new Dictionary<string, int>() : new Dictionary<string, int> { ["HC-001"] = hard, ["HC-010"] = 0 },
        hard, 100, 95, saturday, unassigned, soft, [new SoftScore("SC-001", 1000, 1, soft - 200 * saturday), new SoftScore("SC-002", 200, saturday, 200 * saturday)]);

    private static BenchmarkRun Run(string solver, int seed, AcceptanceMeasures? m, double seconds = 598.25, string commit = "abc") =>
        new(solver, seed, m is null ? SolveStatus.NoSolution : SolveStatus.Feasible, "detail, with \"quotes\"", seconds, m is null ? null : 1.5, m,
            m is { Unassigned: 1 } ? [2] : [], commit, Time);

    private static string Report(AcceptanceMeasures? manual, params BenchmarkRun[] runs) => BenchmarkReport.Markdown(Header, manual, runs, Time);

    private static int Weight(string goal) => goal == "SC-001" ? 1000 : 200;

    [Fact]
    public void Spread_is_mean_sample_deviation_and_median()
    {
        var s = Spread.Of([2, 4, 4, 4, 5, 5, 7, 9])!;
        Assert.Equal((8, 5.0, 4.5, 2.0, 9.0), (s.Count, s.Mean, s.Median, s.Min, s.Max));
        Assert.Equal(Math.Sqrt(32.0 / 7), s.StandardDeviation!.Value, 12);
        Assert.Null(Spread.Of([3])!.StandardDeviation);   // one run has no spread; not 0
        Assert.Null(Spread.Of([]));
    }

    [Fact]
    public async Task Solvers_alternate_with_their_own_seeds_and_every_run_is_scored_by_the_evaluator()
    {
        var instance = CpSatAgreementTests.Random(1);
        var reported = new List<(string, int, int)>();
        var runs = await BenchmarkRunner.RunAsync(instance, new SolveOptions(5, 4) { MaxGenerations = 30 }, [new(Cp, [4]), new(Ga, [4, 9, 7])], [], "abc",
            BenchmarkRunner.DefaultScheduler, (run, result, soFar) =>
            {
                reported.Add((run.Solver, run.Seed, soFar.Count));
                var e = Evaluator.Default().Evaluate(instance, result.Timetable!);
                Assert.Equal(e.SoftPenalty, run.Measures!.SoftPenalty);
                Assert.Equal(e.UnassignedSectionIds, run.UnassignedSectionIds);
                Assert.True(!run.IsFeasible || run.SecondsToFeasible is not null);
                Assert.Equal("abc", run.Commit);
                return Task.CompletedTask;
            }, CancellationToken.None);

        Assert.Equal([(Cp, 4, 1), (Ga, 4, 2), (Ga, 9, 3), (Ga, 7, 4)], reported);
        Assert.Equal(4, runs.Count);
    }

    [Fact]
    public async Task An_interrupted_run_is_left_out_and_the_same_command_does_only_the_rest()
    {
        var instance = CpSatAgreementTests.Random(1);
        using var cts = new CancellationTokenSource();
        var options = new SolveOptions(60, 2);
        var started = new List<int>();
        Task<IReadOnlyList<BenchmarkRun>> Start(IReadOnlyList<BenchmarkRun> earlier, CancellationToken ct) => BenchmarkRunner.RunAsync(
            instance, options, [new(Ga, [1, 2, 3])], earlier, "abc", _ => new Stub(started, ct.CanBeCanceled ? cts : null), (_, _, _) => Task.CompletedTask, ct);

        var first = await Start([], cts.Token);      // cancelled while seed 2 runs
        Assert.Equal(1, Assert.Single(first).Seed);

        started.Clear();
        var all = await Start(first, CancellationToken.None);
        Assert.Equal([2, 3], started);               // seed 1 is not repeated
        Assert.Equal([1, 2, 3], all.Select(r => r.Seed));
        Assert.Same(first[0], all[0]);
    }

    /// <summary>A two-generation GA that notes its seed and, if asked, cancels the benchmark during seed 2.</summary>
    private sealed class Stub(List<int> started, CancellationTokenSource? cancel) : IScheduler
    {
        public Task<SolveResult> SolveAsync(ProblemInstance instance, SolveOptions options, IProgress<SolveProgress>? progress, CancellationToken ct)
        {
            started.Add(options.Seed);
            if (options.Seed == 2) cancel?.Cancel();
            return BenchmarkRunner.DefaultScheduler(Ga).SolveAsync(instance, options with { MaxGenerations = 2 }, progress, ct);
        }
    }

    [Fact]
    public void Report_leads_with_median_spread_and_passed_runs_and_states_the_seeds_and_sources()
    {
        var md = Report(Measures(4, 31, 25_000), Run(Cp, 1, Measures(0, 0, 4_000)),
            Run(Ga, 1, Measures(1, 0, 1_000)), Run(Ga, 2, Measures(0, 1, 2_000, saturday: 8)), Run(Ga, 3, Measures(0, 1, 1_500, saturday: 4)));

        Assert.Equal("## Result: median and spread per solver, acceptance criteria A1–A6 (§19.1, RPT-009, RPT-011)", md.Split('\n').First(l => l.StartsWith("##")));
        Assert.Contains("All 4 runs finished (CP-SAT 1 of 1, GA 3 of 3)", md);
        Assert.Contains("**Different number of seeds (D-58):** CP-SAT 1, GA 3.", md);
        Assert.Contains("| # | Criterion | Target | Manual draft | CP-SAT median (min–max) | CP-SAT mean ± SD | CP-SAT passed | GA median (min–max) |", md);
        Assert.Contains("| A1 | Hard violations | 0 | 4 | 0 (0–0) | 0.0 ± n/a | 1/1 | 0 (0–1) | 0.3 ± 0.6 | 2/3 |", md);
        Assert.Contains("| A4 | 'No to Saturday' breaches | < 7 | 3 | 3 (3–3) | 3.0 ± n/a | 1/1 | 4 (3–8) | 5.0 ± 2.6 | 2/3 |", md);
        Assert.Contains("| All of A1–A6 |  |  |  |  | **1/1** |  |  | **1/3** |", md);
        Assert.Contains("| **Total** |  | 25,000 | 4,000 (4,000–4,000) | 4,000 ± n/a | 1,500 (1,000–2,000) | 1,500 ± 500 |", md);
        // Best: hard violations and unassigned sections come before the soft penalty.
        Assert.Contains("- GA, best of 3: seed 3, soft penalty 1,500; unassigned sections: A, B 2", md);   // FR-058
        foreach (var setting in new[] { "Sections | 149", "Git commit | abc", "Solver build fingerprint | code1", "manual draft) | data1", "Seeds GA | 3: 1, 2, 3" })
            Assert.Contains($"{setting} |", md);
    }

    [Fact]
    public void Incomplete_report_says_so_and_runs_of_several_commits_are_all_named()
    {
        var md = Report(null, Run(Ga, 1, Measures(0, 0, 1_000)), Run(Ga, 2, Measures(0, 0, 1_000), commit: "def"));
        Assert.Contains("Incomplete: 2 of 4 runs finished (CP-SAT 0 of 1, GA 2 of 3)", md);
        Assert.Contains("| Git commit | abc (1 runs), def (1 runs) |", md);
    }

    [Fact]
    public void A_run_without_a_timetable_is_not_available_never_zero_and_never_a_pass()
    {
        var md = Report(Measures(4, 31, 25_070), Run(Cp, 1, null), Run(Ga, 1, Measures(0, 0, 2_000, saturday: 7), 601));
        Assert.Contains("| A1 | Hard violations | 0 | 4 | n/a | n/a | 0/1 | 0 (0–0) | 0.0 ± n/a | 1/1 |", md);
        Assert.Contains("| A4 | 'No to Saturday' breaches | < 7 | 3 | n/a | n/a | 0/1 | 7 (7–7) | 7.0 ± n/a | 0/1 |", md);
        Assert.Contains("| A6 | Run time (s) | ≤ 600 | n/a | n/a | n/a | 0/1 | 601.0 (601.0–601.0) | 601.0 ± n/a | 0/1 |", md);
        Assert.Contains("CP-SAT: 1 run(s) without a timetable count as not passed", md);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(500)]   // the GA then has a generation limit and no time limit
    public void Csv_gives_back_the_same_runs(int? generations)
    {
        var header = Header with { MaxGenerations = generations };
        BenchmarkRun[] runs = [Run(Cp, 1, null), Run(Ga, 1, Measures(2, 1, 2_000)), Run(Ga, 3, Measures(0, 0, 1_500), commit: "def")];
        var manual = Measures(4, 31, 25_070);
        var csv = BenchmarkCsv.Write(header, manual, runs);
        var read = BenchmarkCsv.Read("﻿" + csv, header, Weight);

        // Writing and reporting the runs that were read gives exactly the same files, so nothing is lost by a resume.
        Assert.Equal(csv, BenchmarkCsv.Write(header, manual, read));
        Assert.Equal(BenchmarkReport.Markdown(header, manual, runs, Time), BenchmarkReport.Markdown(header, manual, read, Time));
        Assert.Equal(1_000, read[1].Measures!.SoftScores.Single(s => s.RuleId == "SC-001").Weight);
    }

    [Fact]
    public void Csv_with_other_settings_or_damage_is_refused()
    {
        BenchmarkRun[] runs = [Run(Cp, 1, Measures(0, 0, 4_000)), Run(Ga, 1, Measures(0, 1, 2_000))];
        var csv = BenchmarkCsv.Write(Header, Measures(4, 31, 25_000), runs);
        Assert.Equal(2, BenchmarkCsv.Read(csv, Header, Weight).Count);

        BenchmarkHeader[] others =
        [
            Header with { Snapshot = "data2" }, Header with { Template = "Other" }, Header with { TimeLimitSeconds = 300 },
            Header with { Workers = 4 }, Header with { SolverBuild = "code2" }, Header with { MaxGenerations = 500 },
        ];
        Assert.All(others, h => Assert.Throws<InvalidDataException>(() => BenchmarkCsv.Read(csv, h, Weight)));

        string[] damaged =
        [
            "", csv[..^10], csv.Replace(',', ';'), csv.Replace("598.25", "598,25"), csv.Replace("Feasible", "Great"),
            csv.Replace("2000", "2100"), csv + csv.Split("\r\n")[2] + "\r\n",   // changed total; the same run twice
        ];
        Assert.All(damaged, text => Assert.Throws<InvalidDataException>(() => BenchmarkCsv.Read(text, Header, Weight)));
    }
}
