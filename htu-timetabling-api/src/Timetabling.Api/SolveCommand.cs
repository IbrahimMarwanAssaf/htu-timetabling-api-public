using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver;
using Timetabling.Solver.CpSat;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Genetic;

namespace Timetabling.Api;

/// <summary>
/// Command-line benchmark run (run-benchmark skill, D-35, RPT-011):
/// <c>dotnet run --project src/Timetabling.Api -- solve "Fall 2026/27" [seconds] [workers] [seed] [cpsat|ga|both] ["template name"]</c>.
/// Solves the term (hinted with the imported manual draft) on the same snapshot and limits (RPT-009), saves each
/// result as a new version and prints A1–A6 for the manual draft and each solver, all computed by the shared evaluator.
/// </summary>
public static class SolveCommand
{
    public static async Task<int> RunAsync(IServiceProvider services, string termName, int seconds, int workers, int seed, string engine, string? templateName = null)
    {
        var factory = services.GetRequiredService<IDbContextFactory<TimetablingDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var term = await db.Terms.SingleOrDefaultAsync(t => t.Name == termName);
        if (term is null) { Console.Error.WriteLine($"Term not found: {termName}"); return 2; }

        var builder = new ProblemInstanceBuilder(db);
        int? templateId = null;
        if (templateName is not null)
        {
            templateId = await db.ConstraintTemplates.Where(t => t.Name == templateName).Select(t => (int?)t.Id).SingleOrDefaultAsync();
            if (templateId is null) { Console.Error.WriteLine($"Template not found: {templateName}"); return 2; }
        }
        var instance = await builder.BuildAsync(term.Id, templateId);
        var manualVersion = await db.TimetableVersions.Where(v => v.TermId == term.Id && v.Origin == VersionOrigin.Import)
            .OrderBy(v => v.CreatedAt).FirstOrDefaultAsync();
        var manual = manualVersion is null ? null : await builder.LoadStartAsync(manualVersion.Id);

        var options = new SolveOptions(seconds, workers, seed) { Hint = manual };
        var engines = engine switch
        {
            "ga" => new (string, IScheduler)[] { ("GA", new GeneticScheduler()) },
            "both" => [("CP-SAT", new CpSatScheduler()), ("GA", new GeneticScheduler())],
            _ => [("CP-SAT", new CpSatScheduler())],
        };
        Console.WriteLine($"{term.Name}: {instance.Sections.Count} sections, {instance.Instructors.Count} instructors; limit {seconds} s, " +
                          $"{workers} workers, seed {seed}, template {templateName ?? "default"}; Google.OrTools {typeof(Google.OrTools.Sat.CpModel).Assembly.GetName().Version}");

        var evaluator = Evaluator.Default();
        var man = manual is null ? null : AcceptanceMeasures.From(instance, manual, evaluator.Evaluate(instance, manual));
        var runs = new List<(string Name, SolveResult Result, AcceptanceMeasures M)>();
        foreach (var (name, scheduler) in engines)
        {
            var progress = new Progress<SolveProgress>(p => Console.WriteLine($"  {name} {p.ElapsedSeconds,6:F1} s  objective {p.Objective,12:N0}  ETA {p.EtaSeconds:F0} s"));
            var result = await scheduler.SolveAsync(instance, options, progress, CancellationToken.None);
            Console.WriteLine($"{name}: status {result.Status}, wall time {result.WallSeconds:F1} s, {result.Engine}");
            if (result.Timetable is null) continue;
            var measures = AcceptanceMeasures.From(instance, result.Timetable, evaluator.Evaluate(instance, result.Timetable));
            runs.Add((name, result, measures));
            var version = await SaveAsync(db, term.Id, templateId, templateName, name, options, result, instance);
            Console.WriteLine($"Saved version {version.Id}");
        }

        string Pct(AcceptanceMeasures? a) => a is null ? "n/a" : $"{a.SectionsInPreferredSlot}/{a.SectionsWithPreference} = {a.PreferredShare.ToString("P0", CultureInfo.InvariantCulture)}";
        string Hard(AcceptanceMeasures? a) => a is null ? "n/a" : a.HardTotal == 0 ? "0" : $"{a.HardTotal} ({string.Join(", ", a.HardByRule.Select(e => $"{e.Key} {e.Value}"))})";
        string Row(string id, string label, Func<AcceptanceMeasures, string> f, string? manualValue, string target, Func<AcceptanceMeasures, SolveResult, bool> pass) =>
            $"| {id} | {label} | {manualValue ?? "n/a"} | " + string.Join(" | ", runs.Select(r => $"{f(r.M)} ({(pass(r.M, r.Result) ? "pass" : "fail")})")) + $" | {target} |";

        Console.WriteLine();
        Console.WriteLine("| # | Criterion | Manual draft | " + string.Join(" | ", runs.Select(r => r.Name)) + " | Target |");
        Console.WriteLine("|---|---|---|" + string.Concat(runs.Select(_ => "---|")) + "---|");
        Console.WriteLine(Row("A1", "Hard violations", a => Hard(a), Hard(man), "0", (a, _) => a.HardTotal == 0));
        Console.WriteLine(Row("A2", "Instructor double bookings", a => a.DoubleBookings.ToString(), man?.DoubleBookings.ToString(), "0", (a, _) => a.DoubleBookings == 0));
        Console.WriteLine(Row("A3", "Sections in a preferred slot", Pct, Pct(man), ">= 93 %", (a, _) => a.PreferredShare >= 0.93));
        Console.WriteLine(Row("A4", "'No to Saturday' breaches", a => a.SaturdayBreaches.ToString(), man?.SaturdayBreaches.ToString(), "< 7", (a, _) => a.SaturdayBreaches < 7));
        Console.WriteLine(Row("A5", "Sections without instructor", a => a.Unassigned.ToString(), man?.Unassigned.ToString(), "< 31", (a, _) => a.Unassigned < 31));
        Console.WriteLine("| A6 | Run time | n/a | " + string.Join(" | ", runs.Select(r =>
            $"{r.Result.WallSeconds:F0} s ({(r.Result.WallSeconds <= 600 ? "pass" : "fail")})")) + " | <= 600 s |");
        Console.WriteLine();
        Console.WriteLine("Soft penalty by goal (RPT-002): goal | manual | " + string.Join(" | ", runs.Select(r => r.Name)));
        foreach (var id in runs.SelectMany(r => r.M.SoftScores.Select(s => s.RuleId)).Distinct())
            Console.WriteLine($"  {id} | {man?.SoftScores.FirstOrDefault(x => x.RuleId == id)?.Penalty.ToString("N0") ?? "n/a"} | " +
                              string.Join(" | ", runs.Select(r => r.M.SoftScores.FirstOrDefault(x => x.RuleId == id)?.Penalty.ToString("N0") ?? "n/a")));
        Console.WriteLine($"  total | {man?.SoftPenalty.ToString("N0") ?? "n/a"} | " + string.Join(" | ", runs.Select(r => r.M.SoftPenalty.ToString("N0"))));
        return 0;
    }

    /// <summary>
    /// Saves a result as a new version with its run record, so the version carries its wall time (NFR-002, A6) like an
    /// API run (FR-060). Also used by <see cref="BenchmarkCommand"/> with --save-versions.
    /// </summary>
    internal static async Task<TimetableVersion> SaveAsync(
        TimetablingDbContext db, int termId, int? templateId, string? templateName, string solver, SolveOptions options, SolveResult result,
        Solver.Model.ProblemInstance instance)
    {
        var engine = solver == "GA" ? RunEngine.Genetic : RunEngine.CpSat;
        var finished = DateTimeOffset.UtcNow;
        var run = new Run
        {
            Id = Guid.NewGuid(), TermId = termId, Engine = engine, TemplateId = templateId,
            TimeLimitSeconds = Math.Clamp(options.TimeLimitSeconds, 1, Runs.SolverDefaults.MaxTimeLimitSeconds), Workers = options.Workers, Seed = options.Seed,
            Rules = RunInputs.Rules(instance), DataFingerprint = RunInputs.DataFingerprint(instance, options.Hint),   // FR-046, NFR-010
            Status = RunStatus.Completed, SolverStatus = result.Status.ToString(), EngineDetail = result.Engine,
            Objective = result.Objective, Bound = result.Bound, ElapsedSeconds = result.WallSeconds, EtaSeconds = 0,
            CreatedAt = finished.AddSeconds(-result.WallSeconds), StartedAt = finished.AddSeconds(-result.WallSeconds),
            FinishedAt = finished, WallSeconds = result.WallSeconds,
            FirstFeasibleSeconds = result.Timetable is null ? null : result.FirstFeasibleSeconds,   // RPT-009
        };
        db.Runs.Add(run);
        var version = Runs.VersionWriter.Add(db, termId, engine,
            $"{solver} {JordanTime.Text(DateTimeOffset.UtcNow)} ({options.TimeLimitSeconds} s, seed {options.Seed}, {templateName ?? "default template"}, {result.Status})",
            result.Timetable!, run.Id);
        await db.SaveChangesAsync();
        return version;
    }
}
