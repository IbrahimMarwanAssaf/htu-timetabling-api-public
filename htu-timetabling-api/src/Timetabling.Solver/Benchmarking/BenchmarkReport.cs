using System.Globalization;
using System.Text;
using Timetabling.Solver.Evaluation;

namespace Timetabling.Solver.Benchmarking;

/// <summary>
/// What a benchmark was run with (NFR-010, FR-046). Runs may share one report only if all of this is equal except the
/// plan and the descriptive <see cref="Settings"/>: <see cref="Snapshot"/> is the fingerprint of the data, the template
/// weights and the manual draft; <see cref="SolverBuild"/> that of the solver code and OR-Tools.
/// </summary>
public sealed record BenchmarkHeader(
    string Term, string Template, IReadOnlyList<SolverSeeds> Plan, int TimeLimitSeconds, int? MaxGenerations, int Workers,
    string Snapshot, string SolverBuild, int SectionCount,
    IReadOnlyList<(string Name, string Value)> Settings, IReadOnlyDictionary<int, string> SectionNames)
{
    /// <summary>With a generation limit the GA has no time limit; CP-SAT never has a generation limit.</summary>
    public (int? Seconds, int? Generations) LimitOf(string solver) =>
        solver == BenchmarkRunner.Ga && MaxGenerations is { } g ? (null, g) : (TimeLimitSeconds, null);
}

/// <summary>Mean, sample standard deviation (n − 1; null for one value), median and range of one measure over the seeds.</summary>
public sealed record Spread(int Count, double Mean, double? StandardDeviation, double Median, double Min, double Max)
{
    public static Spread? Of(IEnumerable<double> values)
    {
        var v = values.Order().ToArray();
        if (v.Length == 0) return null;
        var mean = v.Average();
        double? sd = v.Length < 2 ? null : Math.Sqrt(v.Sum(x => (x - mean) * (x - mean)) / (v.Length - 1));
        var median = v.Length % 2 == 1 ? v[v.Length / 2] : (v[v.Length / 2 - 1] + v[v.Length / 2]) / 2;
        return new Spread(v.Length, mean, sd, median, v[0], v[^1]);
    }
}

/// <summary>
/// Markdown report of a benchmark (RPT-009, RPT-011, RPT-002, §19.1, D-58): median, spread and passed runs per solver
/// first. Only formats what the shared evaluator computed (<see cref="AcceptanceMeasures"/>) plus the run time; a
/// missing value is "n/a", never zero.
/// </summary>
public static class BenchmarkReport
{
    private const string None = "n/a";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>A measure of §19.1 with its target; <see cref="Pass"/> decides, the texts only display.</summary>
    private sealed record Criterion(
        string Id, string Label, string Target, int Decimals, Func<BenchmarkRun, double?> Value, Func<BenchmarkRun, bool> Pass);

    private static readonly Criterion[] Criteria =
    [
        new("A1", "Hard violations", "0", 0, r => r.Measures?.HardTotal, r => r.Measures is { HardTotal: 0 }),
        new("A2", "Instructor double bookings", "0", 0, r => r.Measures?.DoubleBookings, r => r.Measures is { DoubleBookings: 0 }),
        new("A3", "Sections in a preferred slot (%)", "≥ 93", 1, r => Share(r.Measures), r => Share(r.Measures) >= 93),
        new("A4", "'No to Saturday' breaches", "< 7", 0, r => r.Measures?.SaturdayBreaches, r => r.Measures is { SaturdayBreaches: < 7 }),
        new("A5", "Sections without instructor", "< 31", 0, r => r.Measures?.Unassigned, r => r.Measures is { Unassigned: < 31 }),
        // A run that gave no timetable has a run time, but it must not count as a pass.
        new("A6", "Run time (s)", "≤ 600", 1, r => r.Measures is null ? null : r.WallSeconds, r => r.Measures is not null && r.WallSeconds <= 600),
    ];

    internal static double? Share(AcceptanceMeasures? m) => m is null or { SectionsWithPreference: 0 } ? null : 100 * m.PreferredShare;

    internal static bool PassesAll(BenchmarkRun r) => Criteria.All(c => c.Pass(r));

    public static string Markdown(BenchmarkHeader h, AcceptanceMeasures? manual, IReadOnlyList<BenchmarkRun> runs, DateTimeOffset now)
    {
        var b = new StringBuilder();
        void Line(string s = "") => b.Append(s).Append('\n');
        void Row(params IEnumerable<string> cells) => Line($"| {string.Join(" | ", cells)} |");
        void Table(params IReadOnlyList<string> head) { Row(head); Row(head.Select(_ => "---")); }

        // Solvers with at least one finished run, in the order of the plan, each with its runs by seed.
        var bySolver = h.Plan.Select(p => (p.Solver, Runs: runs.Where(r => r.Solver == p.Solver).OrderBy(r => r.Seed).ToList()))
            .Where(x => x.Runs.Count > 0).ToList();
        // The manual draft as a pseudo-run, so it goes through the same formatting; it has no run time.
        var draft = new BenchmarkRun("Manual draft", 0, SolveStatus.Feasible, "", 0, null, manual, [], "", now);

        Line($"# Benchmark {h.Term}: {string.Join(" vs ", h.Plan.Select(p => p.Solver))}");
        Line();
        var planned = h.Plan.Sum(p => p.Seeds.Count);
        var counts = string.Join(", ", h.Plan.Select(p => $"{p.Solver} {runs.Count(r => r.Solver == p.Solver)} of {p.Seeds.Count}"));
        Line(runs.Count < planned
            ? $"**Incomplete: {runs.Count} of {planned} runs finished ({counts}).** Last update {now:yyyy-MM-dd HH:mm zzz}. Start the same command again to run the rest."
            : $"All {planned} runs finished ({counts}), {now:yyyy-MM-dd HH:mm zzz}.");
        Line();
        Line("Every solver gets the same data snapshot, template and number of workers (D-58). All measures come from the shared evaluator (NFR-006); run times are measured by the solvers.");
        Line();
        if (bySolver.Select(x => x.Runs.Count).Distinct().Count() > 1)
        {
            Line($"**Different number of seeds (D-58):** {string.Join(", ", bySolver.Select(x => $"{x.Solver} {x.Runs.Count}"))}. Compare the medians and the share of passed runs. " +
                 "The best of more runs is better by chance alone, so the best runs are not directly comparable.");
            Line();
        }

        Line("## Result: median and spread per solver, acceptance criteria A1–A6 (§19.1, RPT-009, RPT-011)");
        Line();
        Table([.. (string[])["#", "Criterion", "Target", "Manual draft"],
            .. bySolver.SelectMany(x => (string[])[$"{x.Solver} median (min–max)", $"{x.Solver} mean ± SD", $"{x.Solver} passed"])]);
        foreach (var c in Criteria)
            Row([c.Id, c.Label, c.Target, c.Id == "A6" ? None : Number(c.Value(draft), c.Decimals), .. bySolver.SelectMany(x =>
                (string[])[.. Cells(x.Runs.Select(c.Value), c.Decimals), $"{x.Runs.Count(c.Pass)}/{x.Runs.Count}"])]);
        Row([.. (string[])["", "All of A1–A6", "", ""], .. bySolver.SelectMany(x => (string[])["", "", $"**{x.Runs.Count(PassesAll)}/{x.Runs.Count}**"])]);
        Row([.. (string[])["", "Soft penalty (RPT-002)", "lower is better", Number(manual?.SoftPenalty, 0)],
            .. bySolver.SelectMany(x => (string[])[.. Cells(x.Runs.Select(r => (double?)r.Measures?.SoftPenalty), 0), ""])]);
        Row([.. (string[])["", "First feasible timetable (s)", "", None],
            .. bySolver.SelectMany(x => (string[])[.. Cells(x.Runs.Select(r => r.SecondsToFeasible), 1), ""])]);
        Line();
        Line("SD = sample standard deviation over the seeds. Passed = runs that meet the target, out of all runs of the solver.");
        foreach (var (solver, mine) in bySolver.Where(x => x.Runs.Any(r => r.Measures is null)))
            Line($"{solver}: {mine.Count(r => r.Measures is null)} run(s) without a timetable count as not passed and are left out of median, mean and spread.");
        Line();

        Line("## Soft penalty by goal (RPT-002)");
        Line();
        Table([.. (string[])["Goal", "Weight", "Manual draft"], .. bySolver.SelectMany(x => (string[])[$"{x.Solver} median (min–max)", $"{x.Solver} mean ± SD"])]);
        foreach (var (id, weight) in Goals(manual, runs))
            Row([id, weight.ToString(Inv), Number(Score(manual, id)?.Penalty, 0), .. bySolver.SelectMany(x => Cells(x.Runs.Select(r => (double?)Score(r.Measures, id)?.Penalty), 0))]);
        Row([.. (string[])["**Total**", "", Number(manual?.SoftPenalty, 0)], .. bySolver.SelectMany(x => Cells(x.Runs.Select(r => (double?)r.Measures?.SoftPenalty), 0))]);
        Line();
        Line("For instructors whose priority is 'Course', SC-001 and SC-004 swap weights (SC-003, D-47). The medians of the goals need not add up to the median of the total.");
        Line();

        Line("## All runs (RPT-009)");
        Line();
        Table("Solver", "Seed", "Status", "A1", "A2", "A3 (%)", "A4", "A5", "A6 (s)", "First feasible (s)", "Soft penalty", "All passed", "Finished", "Detail");
        string[] Values(BenchmarkRun r) => [HardText(r.Measures), .. Criteria[1..5].Select(c => Number(c.Value(r), c.Decimals))];
        if (manual is not null)
            Row([.. (string[])["Manual draft", "", ""], .. Values(draft), None, None, Number(manual.SoftPenalty, 0), "", "", ""]);
        foreach (var r in bySolver.SelectMany(x => x.Runs))
            Row([r.Solver, r.Seed.ToString(Inv), r.Status.ToString(), .. Values(r), Number(r.WallSeconds, 1), Number(r.SecondsToFeasible, 1),
                Number(r.Measures?.SoftPenalty, 0), PassesAll(r) ? "yes" : "no", r.FinishedAt.ToString("yyyy-MM-dd HH:mm", Inv), r.Engine]);
        Line();

        Line("## Best run per solver (FR-058)");
        Line();
        Line("Fewest hard violations, then fewest unassigned sections, then lowest soft penalty.");
        Line();
        foreach (var (solver, mine) in bySolver)
        {
            var best = mine.MinBy(r => r.Rank)!;
            Line($"- {solver}, best of {mine.Count}: " + (best.Measures is not { } m ? None
                : $"seed {best.Seed}, soft penalty {Number(m.SoftPenalty, 0)}; unassigned sections: " + (best.UnassignedSectionIds.Count == 0 ? "none"
                    : string.Join(", ", best.UnassignedSectionIds.Select(id => h.SectionNames.GetValueOrDefault(id, $"section {id}"))))));
        }
        Line();

        Line("## Settings (NFR-010)");
        Line();
        Table("Setting", "Value");
        Row("Term", h.Term);
        Row("Template", h.Template);
        Row("Sections", h.SectionCount.ToString(Inv));
        Row("Snapshot fingerprint (data, template weights, manual draft)", h.Snapshot);
        foreach (var p in h.Plan) Row($"Seeds {p.Solver}", $"{p.Seeds.Count}: {string.Join(", ", p.Seeds)}");
        foreach (var p in h.Plan) Row($"Limit {p.Solver}", h.LimitOf(p.Solver).Seconds is { } s ? $"{s} s per run" : $"{h.MaxGenerations} generations per run, no time limit");
        Row("Workers", h.Workers.ToString(Inv));
        var commits = runs.Select(r => r.Commit).Distinct().ToList();
        Row("Git commit", commits.Count == 0 ? None : string.Join(", ", commits.Select(c => commits.Count == 1 ? c : $"{c} ({runs.Count(r => r.Commit == c)} runs)")));
        Row("Solver build fingerprint", h.SolverBuild + (commits.Count > 1 ? " (the same for every run: the commits differ only outside the solver library)" : ""));
        foreach (var (name, value) in h.Settings) Row(name, value);
        return b.ToString();
    }

    internal static IReadOnlyList<(string Id, int Weight)> Goals(AcceptanceMeasures? manual, IReadOnlyList<BenchmarkRun> runs) =>
        runs.Select(r => r.Measures).Append(manual).OfType<AcceptanceMeasures>().SelectMany(m => m.SoftScores)
            .GroupBy(s => s.RuleId).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (g.Key, g.First().Weight)).ToList();

    internal static SoftScore? Score(AcceptanceMeasures? m, string goal) => m?.SoftScores.FirstOrDefault(s => s.RuleId == goal);

    internal static string HardByRule(AcceptanceMeasures m) => string.Join("; ", m.HardByRule.Select(e => $"{e.Key} {e.Value}"));

    private static string HardText(AcceptanceMeasures? m) =>
        m is null ? None : m.HardTotal == 0 ? "0" : $"{m.HardTotal} ({HardByRule(m)})";

    private static string Number(double? v, int decimals) => v?.ToString($"N{decimals}", Inv) ?? None;

    /// <summary>"median (min–max)" and "mean ± SD". The median of an even number of counts can be a half: one decimal then.</summary>
    private static string[] Cells(IEnumerable<double?> values, int decimals)
    {
        if (Spread.Of(values.OfType<double>()) is not { } s) return [None, None];
        var median = Number(s.Median, decimals == 0 && s.Median % 1 != 0 ? 1 : decimals);
        var mean = s.Max <= 100 || decimals > 0 ? 1 : 0;   // counts need a decimal, penalties in the thousands do not
        return [$"{median} ({Number(s.Min, decimals)}–{Number(s.Max, decimals)})", $"{Number(s.Mean, mean)} ± {Number(s.StandardDeviation, mean)}"];
    }
}
