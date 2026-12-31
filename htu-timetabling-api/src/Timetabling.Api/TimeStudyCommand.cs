using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver;
using Timetabling.Solver.Benchmarking;
using Timetabling.Solver.CpSat;
using Timetabling.Solver.Genetic;

namespace Timetabling.Api;

/// <summary>
/// How good are CP-SAT and the GA after 100, 200, … seconds (RPT-009, NFR-002)?
/// <c>dotnet run -c Release --project src/Timetabling.Api -- benchmark time "Fall 2026/27" "Benchmark: Saturday 200" 1800
/// --seeds 1,2,3,4,5 [--points 100,200,300,400,500,600] [--workers 8] [--rest 0] [--no-hint] [--out folder]</c>.
/// Each run is made once with the longest time, and the best timetable so far is noted at every point: both solvers only
/// ever improve, so separate runs of 100, 200, … seconds would mostly repeat the same work. Both get the same seeds.
/// Only reads the database. Results are written after every run; the same command started again does only the missing ones.
/// </summary>
public static class TimeStudyCommand
{
    private const int MaxSeconds = 3600;   // a study only: runs started in the system keep the limit of NFR-002
    private const string Usage = """
        Usage: benchmark time "<term>" "<template>" <seconds 10-3600> --seeds 1,2,3 [--points 100,200,300] [--workers <N>] [--rest <seconds>] [--no-hint] [--out <folder>]
        """;

    public sealed record Arguments(string Term, string Template, int Seconds, IReadOnlyList<int> Seeds, IReadOnlyList<int> Points, int Workers, int Rest, bool NoHint, string Folder);

    /// <summary>The best timetable at one point. Null values: the solver had no timetable yet (never written as zero).</summary>
    public sealed record Sample(string Solver, int Seed, int Second, int? Hard, int? Unassigned, long? Soft, long? Bound)
    {
        public static Sample From(string solver, int seed, int second, long? objective, long? bound)
        {
            if (objective is not { } o) return new(solver, seed, second, null, null, null, bound);
            var hard = (int)(o / GeneticScheduler.HardPenalty);
            var rest = o % GeneticScheduler.HardPenalty;
            return new(solver, seed, second, hard, (int)(rest / CpSatScheduler.UnassignedPenalty), rest % CpSatScheduler.UnassignedPenalty, bound);
        }
    }

    public static Arguments? Parse(IReadOnlyList<string> args)
    {
        string[] known = ["--seeds", "--points", "--workers", "--rest", "--out"];
        var plain = new List<string>();
        var named = new Dictionary<string, string>();
        var noHint = false;
        for (var i = 0; i < args.Count; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) plain.Add(args[i]);
            else if (args[i] == "--no-hint") noHint = true;
            else if (!known.Contains(args[i]) || i + 1 == args.Count || !named.TryAdd(args[i], args[++i])) return null;
        }
        if (plain.Count != 3 || Number(plain[2]) is not (>= 10 and <= MaxSeconds and var seconds)) return null;
        if (Numbers(named.GetValueOrDefault("--seeds")) is not { } seeds) return null;
        var points = named.TryGetValue("--points", out var text) ? Numbers(text) : Enumerable.Range(1, seconds / 100).Select(n => n * 100).Append(seconds).Distinct().ToList();
        if (points is null || points.Any(p => p < 1 || p > seconds)) return null;
        if (Number(named.GetValueOrDefault("--workers") ?? "8") is not (>= 1 and var workers)) return null;
        if (Number(named.GetValueOrDefault("--rest") ?? "0") is not (>= 0 and <= 3600 and var rest)) return null;
        return new(plain[0], plain[1], seconds, seeds, points.Order().ToList(), workers, rest, noHint, named.GetValueOrDefault("--out") ?? "benchmark-results");
    }

    private static int? Number(string s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;
    private static List<int>? Numbers(string? s)
    {
        var all = s?.Split(',').Select(Number).ToList();
        return all is null || all.Contains(null) || all.Distinct().Count() != all.Count ? null : all.OfType<int>().ToList();
    }

    /// <summary>
    /// The best objective known at each point. A solver stops a few seconds before its limit, so the end result counts for
    /// the last point; an earlier point takes only what was reported by then.
    /// </summary>
    public static List<Sample> At(string solver, int seed, IReadOnlyList<int> points, int limit, IReadOnlyList<(double Second, long Objective, long Bound)> trace, SolveResult result) =>
        points.Select(p =>
        {
            var known = trace.Where(t => t.Second <= p).ToList();
            long? best = known.Count == 0 ? null : known.Min(t => t.Objective), bound = known.Count == 0 ? null : known.Max(t => t.Bound);
            if (result.Timetable is not null && (p >= limit || p >= result.WallSeconds))
                (best, bound) = (Math.Min(best ?? long.MaxValue, result.Objective), Math.Max(bound ?? 0, result.Bound));
            return Sample.From(solver, seed, p, best, solver == BenchmarkRunner.CpSat ? bound : null);   // the GA has no bound
        }).ToList();

    private sealed class Trace : IProgress<SolveProgress>
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();   // model building included, like A6
        public List<(double, long, long)> Points { get; } = [];
        public void Report(SolveProgress p) { lock (Points) Points.Add((_clock.Elapsed.TotalSeconds, p.Objective, p.Bound)); }
    }

    public static async Task<int> RunAsync(IServiceProvider services, IReadOnlyList<string> args)
    {
        if (Parse(args) is not { } a) { Console.Error.WriteLine(Usage); return 2; }
        await using var db = await services.GetRequiredService<IDbContextFactory<TimetablingDbContext>>().CreateDbContextAsync();
        if (await db.Terms.SingleOrDefaultAsync(t => t.Name == a.Term) is not { } term) { Console.Error.WriteLine($"Term not found: {a.Term}"); return 2; }
        if (await db.ConstraintTemplates.SingleOrDefaultAsync(t => t.Name == a.Template) is not { } template) { Console.Error.WriteLine($"Template not found: {a.Template}"); return 2; }
        var builder = new ProblemInstanceBuilder(db);
        var instance = await builder.BuildAsync(term.Id, template.Id);   // one snapshot for every run (NFR-006)
        var draft = await db.TimetableVersions.Where(v => v.TermId == term.Id && v.Origin == VersionOrigin.Import).OrderBy(v => v.CreatedAt).FirstOrDefaultAsync();
        var hint = a.NoHint || draft is null ? null : await builder.LoadStartAsync(draft.Id);

        Directory.CreateDirectory(a.Folder);
        var snapshot = RunInputs.Fingerprint(new { a.Term, a.Template, instance, hint, a.Points });
        var file = Path.GetFullPath(Path.Combine(a.Folder, $"time-study-{a.Seconds}s-{a.Workers}w{(hint is null ? "-nohint" : "")}-{snapshot}"));
        var samples = File.Exists(file + ".csv") ? Read(await File.ReadAllLinesAsync(file + ".csv")) : [];
        var first = true;
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        Console.WriteLine($"{a.Term}, {a.Template}, {instance.Sections.Count} sections, {a.Seconds} s, {a.Workers} workers, {(hint is null ? "no hint" : "manual draft as hint")}; results: {file}.md and .csv");
        foreach (var (solver, seed) in BenchmarkRunner.Order([new(BenchmarkRunner.CpSat, a.Seeds), new(BenchmarkRunner.Ga, a.Seeds)]))
        {
            if (samples.Any(s => s.Solver == solver && s.Seed == seed)) continue;
            try { if (!first) await Task.Delay(TimeSpan.FromSeconds(a.Rest), cts.Token); } catch (OperationCanceledException) { }
            first = false;
            if (cts.IsCancellationRequested) break;
            var trace = new Trace();
            var result = await BenchmarkRunner.DefaultScheduler(solver).SolveAsync(instance, new SolveOptions(a.Seconds, a.Workers, seed) { Hint = hint }, trace, cts.Token);
            if (cts.IsCancellationRequested) break;   // it had less time than the others
            samples.AddRange(At(solver, seed, a.Points, a.Seconds, trace.Points, result));
            await File.WriteAllTextAsync(file + ".csv", Csv(samples), new UTF8Encoding(true));
            await File.WriteAllTextAsync(file + ".md", Report(a, instance.Sections.Count, hint is not null, samples), new UTF8Encoding(false));
            var last = samples[^1];
            Console.WriteLine($"{JordanTime.Text(DateTimeOffset.UtcNow)} {solver} seed {seed}: {result.Status} after {result.WallSeconds:F0} s; unassigned {last.Unassigned}, soft {last.Soft}");
        }
        return cts.IsCancellationRequested ? 1 : 0;
    }

    private const string Head = "solver,seed,second,hard,unassigned,soft,bound";
    public static string Csv(IEnumerable<Sample> samples) =>
        string.Join("\n", samples.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Solver},{s.Seed},{s.Second},{s.Hard},{s.Unassigned},{s.Soft},{s.Bound}")).Prepend(Head)) + "\n";
    public static List<Sample> Read(IEnumerable<string> lines)
    {
        static int? I(string s) => s.Length == 0 ? null : int.Parse(s, CultureInfo.InvariantCulture);
        static long? L(string s) => s.Length == 0 ? null : long.Parse(s, CultureInfo.InvariantCulture);
        return lines.Skip(1).Where(l => l.Length > 0).Select(l => l.Split(',')).Select(c => new Sample(c[0], I(c[1])!.Value, I(c[2])!.Value, I(c[3]), I(c[4]), L(c[5]), L(c[6]))).ToList();
    }

    public static string Report(Arguments a, int sections, bool hinted, IReadOnlyList<Sample> samples)
    {
        var text = new StringBuilder().AppendLine($"# Time study {a.Term}: CP-SAT and GA after {a.Points[0]} to {a.Points[^1]} seconds").AppendLine()
            .AppendLine($"{sections} sections, template {a.Template}, {a.Workers} workers, seeds {string.Join(", ", a.Seeds)} for both solvers, {(hinted ? "the manual draft as the start" : "no start timetable")}. {samples.Select(s => (s.Solver, s.Seed)).Distinct().Count()} of {a.Seeds.Count * 2} runs finished.").AppendLine()
            .AppendLine($"Each run was made once with {a.Seconds} seconds; the best timetable so far was noted at each point. Lower is better. Median over the seeds, lowest and highest in brackets. 'Valid' = no hard violation and every section has an instructor; the penalty counts only valid timetables.").AppendLine()
            .AppendLine("| Seconds | CP-SAT valid | CP-SAT soft penalty | GA valid | GA soft penalty |").AppendLine("|---|---|---|---|---|");
        string Cell(string solver, int p)
        {
            var all = samples.Where(s => s.Solver == solver && s.Second == p).ToList();
            var soft = all.Where(s => s is { Hard: 0, Unassigned: 0 }).Select(s => s.Soft!.Value).Order().ToList();
            var median = soft.Count == 0 ? "n/a" : string.Create(CultureInfo.InvariantCulture, $"{(soft[(soft.Count - 1) / 2] + soft[soft.Count / 2]) / 2.0:#,0} ({soft[0]:#,0}–{soft[^1]:#,0})");
            return $"{soft.Count}/{all.Count} | {median}";
        }
        foreach (var p in a.Points) text.AppendLine($"| {p} | {Cell(BenchmarkRunner.CpSat, p)} | {Cell(BenchmarkRunner.Ga, p)} |");
        return text.ToString();
    }
}
