using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Runs;
using Timetabling.Domain;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver;
using Timetabling.Solver.Benchmarking;
using Timetabling.Solver.CpSat;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Genetic;
using Timetabling.Solver.Model;

namespace Timetabling.Api;

/// <summary>
/// The owner's trial of the change weight (SC-013, D-59): re-optimises one starting version with several weights, with
/// CP-SAT and the GA and the same seed, and writes one Markdown table.
/// <c>dotnet run --project src/Timetabling.Api -- benchmark changes "Fall 2026/27" "Benchmark: Saturday 200" &lt;version id&gt; 120
/// --unavailable 12:Sun [--weights 200,500,1000] [--seed 1] [--workers 8] [--out folder]</c>.
/// --unavailable makes the starting version need a new run: that instructor can't teach on that day. It changes only the
/// snapshot in memory. The database is only read.
/// </summary>
public static class ChangeTrialCommand
{
    private const string Usage = """
        Usage: benchmark changes "<term>" "<template>" <starting version id> <seconds 1-600>
               [--unavailable <instructor id>:<Sat|Sun|Mon|Tue|Wed|Thu>] [--weights 200,500,1000] [--seed 1] [--workers 8] [--out <folder>]
        """;

    public sealed record Arguments(
        string Term, string Template, Guid VersionId, int Seconds, (int InstructorId, TeachingDays Day)? Unavailable,
        IReadOnlyList<int> Weights, int Seed, int Workers, string Folder);

    /// <summary>Null when an argument is missing, wrong or given twice.</summary>
    public static Arguments? Parse(IReadOnlyList<string> args)
    {
        string[] known = ["--unavailable", "--weights", "--seed", "--workers", "--out"];
        var plain = new List<string>();
        var named = new Dictionary<string, string>();
        for (var i = 0; i < args.Count; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) plain.Add(args[i]);
            else if (!known.Contains(args[i]) || i + 1 == args.Count || !named.TryAdd(args[i], args[++i])) return null;
        }
        static int? Number(string s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;

        if (plain.Count != 4 || !Guid.TryParse(plain[2], out var version)) return null;
        if (Number(plain[3]) is not (>= 1 and <= SolverDefaults.MaxTimeLimitSeconds and var seconds)) return null;   // NFR-002
        if (Number(named.GetValueOrDefault("--seed", "1")) is not { } seed) return null;
        if (Number(named.GetValueOrDefault("--workers", "8")) is not (>= 1 and var workers)) return null;
        var weights = named.GetValueOrDefault("--weights", "200,500,1000").Split(',').Select(Number).ToList();
        if (weights.Any(w => w is null or > MinimalChange.MaxWeight) || weights.Distinct().Count() != weights.Count) return null;
        (int, TeachingDays)? unavailable = null;
        if (named.TryGetValue("--unavailable", out var u))
        {
            if (u.Split(':') is not [var id, var name] || Number(id) is not { } instructor) return null;
            var day = Enum.GetValues<TeachingDays>().FirstOrDefault(d => d != TeachingDays.None && d.ToString() == name);
            if (day == TeachingDays.None) return null;
            unavailable = (instructor, day);
        }
        return new Arguments(plain[0], plain[1], version, seconds, unavailable, weights.OfType<int>().ToList(), seed, workers,
            named.GetValueOrDefault("--out", "benchmark-results"));
    }

    public static async Task<int> RunAsync(IServiceProvider services, IReadOnlyList<string> rawArgs)
    {
        if (Parse(rawArgs) is not { } a) { Console.Error.WriteLine(Usage); return 2; }

        ProblemInstance before;
        Timetable start;
        string versionName;
        await using (var db = await services.GetRequiredService<IDbContextFactory<TimetablingDbContext>>().CreateDbContextAsync())
        {
            if (await db.Terms.SingleOrDefaultAsync(t => t.Name == a.Term) is not { } term)
            { Console.Error.WriteLine($"Term not found: {a.Term}"); return 2; }
            if (await db.ConstraintTemplates.SingleOrDefaultAsync(t => t.Name == a.Template) is not { } template)
            { Console.Error.WriteLine($"Template not found: {a.Template}"); return 2; }
            if (await db.TimetableVersions.SingleOrDefaultAsync(v => v.Id == a.VersionId && v.TermId == term.Id) is not { } version)
            { Console.Error.WriteLine($"Version {a.VersionId} not found in {a.Term}"); return 2; }
            versionName = version.Name;
            var builder = new ProblemInstanceBuilder(db);
            before = await builder.BuildAsync(term.Id, template.Id, version.Id);   // with its locks, like a run from this version
            start = await builder.LoadStartAsync(version.Id);
        }

        var instance = before;
        var change = "none";
        if (a.Unavailable is { } u)
        {
            if (before.Instructors.All(i => i.Id != u.InstructorId)) { Console.Error.WriteLine($"Instructor {u.InstructorId} not found"); return 2; }
            var days = before.Patterns.ToDictionary(p => p.Id, p => p.Days);
            var all = start.Placements.Where(p => p.InstructorId == u.InstructorId).ToList();
            change = $"instructor {u.InstructorId} becomes unavailable on {u.Day}, all slots (HC-006). The starting version gives this instructor " +
                     $"{all.Count} sections, {all.Count(p => days[p.PatternId].HasFlag(u.Day))} of them on {u.Day}";
            instance = before with
            {
                Instructors = before.Instructors.Select(i => i.Id != u.InstructorId ? i : i with
                {
                    Unavailable = i.Unavailable.Concat(Enumerable.Range(1, before.SlotCount).Select(s => (u.Day, s))).ToHashSet(),
                }).ToList(),
            };
        }

        var text = new StringBuilder();
        text.AppendLine($"# Change weight trial (SC-013, D-59): {a.Seconds} s per run").AppendLine();
        text.AppendLine($"- Term and template: {a.Term}, {a.Template}");
        text.AppendLine($"- Starting version: {versionName} (`{a.VersionId}`)");
        text.AppendLine($"- Change made by hand, in memory only: {change}");
        text.AppendLine($"- Both solvers: {a.Seconds} s, {a.Workers} workers, seed {a.Seed}, the starting version as hint; {DateTime.Now:yyyy-MM-dd HH:mm}");
        text.AppendLine("- Soft penalty is without the cost of the changes, so the rows can be compared. Sections = sections with at least one change. " +
            "Result Optimal = proven best for that weight; Feasible = the best found in the time.").AppendLine();
        text.AppendLine("| Solver | Weight | Changes | Time / hall / instructor | Sections | A1 hard | A2 double | A3 preferred | A4 Saturday | A5 unassigned | Soft penalty | Result | Run time |");
        text.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        Directory.CreateDirectory(a.Folder);
        var file = Path.GetFullPath(Path.Combine(a.Folder, $"change-trial-{DateTime.Now:yyyyMMdd-HHmm}-{a.Seconds}s.md"));

        async Task RowAsync(string solver, string weight, ProblemInstance scored, Timetable? t, string status, string time)
        {
            string row;
            if (t is null) row = $"| {solver} | {weight} | no timetable | | | | | | | | | {status} | {time} |";
            else
            {
                var m = AcceptanceMeasures.From(scored, t, Evaluator.Default().Evaluate(scored, t));
                var c = ChangeCounts.Between(start, t, scored.OnlineSectionIds());
                var from = start.Placements.ToDictionary(p => p.SectionId);
                var sections = t.Placements.Count(p => from.TryGetValue(p.SectionId, out var f) &&
                    ChangeCounts.Between(new Timetable([f]), new Timetable([p]), scored.OnlineSectionIds()).Total > 0);
                row = string.Create(CultureInfo.InvariantCulture,
                    $"| {solver} | {weight} | {c.Total} | {c.Time} / {c.Hall} / {c.Instructor} | {sections} of {scored.Sections.Count} | {m.HardTotal} | {m.DoubleBookings} | " +
                    $"{m.PreferredShare:P1} | {m.SaturdayBreaches} | {m.Unassigned} | {m.SoftPenalty:N0} | {status} | {time} |");
            }
            text.AppendLine(row);
            Console.WriteLine(row);
            await File.WriteAllTextAsync(file, text.ToString());   // after every run, so an interruption loses one run
        }

        Console.WriteLine($"Results: {file}");
        await RowAsync("Starting version, before the change", "–", before, start, "–", "–");
        if (a.Unavailable is not null) await RowAsync("Starting version, after the change", "–", instance, start, "–", "–");
        foreach (var solver in new[] { BenchmarkRunner.CpSat, BenchmarkRunner.Ga })
            foreach (var weight in a.Weights)
            {
                var result = await BenchmarkRunner.DefaultScheduler(solver).SolveAsync(instance.ReoptimisedFrom(start, weight),
                    new SolveOptions(a.Seconds, a.Workers, a.Seed) { Hint = start }, null, CancellationToken.None);
                if (result.Timetable is { } found)
                {
                    // The solver and the shared evaluator must count the same (NFR-006), also on the real data. Until
                    // CP-SAT has proven its result, its objective may be higher: it may not yet have noticed that a clash group
                    // already meets SC-019. It can never be lower.
                    var e = Evaluator.Default().Evaluate(instance.ReoptimisedFrom(start, weight), found);
                    var expected = GeneticScheduler.HardPenalty * e.HardViolations.Count + CpSatScheduler.UnassignedPenalty * e.UnassignedSectionIds.Count + e.SoftPenalty;
                    var proven = solver == BenchmarkRunner.Ga || result.Status == SolveStatus.Optimal;
                    if (proven ? expected != result.Objective : expected > result.Objective)
                        throw new InvalidOperationException($"{solver}, weight {weight}: objective {result.Objective}, evaluator {expected}.");
                }
                // Scored on the snapshot without SC-013, so the soft penalty is the timetable's own.
                await RowAsync(solver, weight.ToString(CultureInfo.InvariantCulture), instance, result.Timetable, result.Status.ToString(),
                    result.WallSeconds.ToString("F0", CultureInfo.InvariantCulture) + " s");
            }
        return 0;
    }
}
