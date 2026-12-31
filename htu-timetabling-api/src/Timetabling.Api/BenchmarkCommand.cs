using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Runs;
using Timetabling.Domain;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver;
using Timetabling.Solver.Benchmarking;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Genetic;
using Timetabling.Solver.Model;

namespace Timetabling.Api;

/// <summary>
/// CP-SAT vs GA over several seeds (RPT-009, RPT-011, D-35, D-49, D-58):
/// <c>dotnet run --project src/Timetabling.Api -- benchmark "Fall 2026/27" "Benchmark: Saturday 200" 600
/// --cpsat-seeds 1,2,3,4,5 --ga-seeds 1,2,3,4,5,6,7,8,9,10 [--workers 8] [--out folder] [--generations N] [--save-versions] [--no-hint]</c>,
/// or with the same seeds for both solvers: <c>… 600 1,2,3 [workers] [--engines cpsat|ga|both]</c>.
/// Writes one Markdown report and one CSV file after every run. Their name follows from the settings, so the same
/// command started again finds the finished runs and only does the rest; more seeds can be added the same way.
/// It only reads the database, unless --save-versions asks for a version per run.
/// --no-hint starts both solvers without the manual draft (supporting check B4, D-67); the draft stays in the report as
/// the baseline, and the results get their own file, so they never mix with the main benchmark.
/// --sections 25 uses a synthetic smaller data set of about 25 % of the sections (<see cref="SizeSample"/>; NFR-003,
/// RPT-010), also with its own file. Its timetables are never saved as versions.
/// </summary>
public static class BenchmarkCommand
{
    private const string Usage = """
        Usage: benchmark "<term>" "<template>" <seconds 1-600> --cpsat-seeds 1,2,3 --ga-seeds 1,2,3,4,5 [options]
           or: benchmark "<term>" "<template>" <seconds 1-600> <seeds for both, e.g. 1,2,3> [workers] [--engines cpsat|ga|both] [options]
        Options: [--workers <N>] [--out <folder>] [--generations <N>] [--save-versions] [--no-hint] [--sections <percent 1-99>]
        """;

    public sealed record Arguments(
        string Term, string Template, int Seconds, IReadOnlyList<SolverSeeds> Plan, int Workers, string Folder, int? Generations, bool SaveVersions, bool NoHint)
    {
        /// <summary>Share of the sections in a synthetic smaller data set (RPT-010); null = the real term.</summary>
        public int? Percent { get; init; }
    }

    /// <summary>Null when an argument is missing, wrong or given twice: a typing error must not start a run of hours.</summary>
    public static Arguments? Parse(IReadOnlyList<string> args)
    {
        string[] known = ["--out", "--engines", "--generations", "--workers", "--cpsat-seeds", "--ga-seeds", "--sections"];
        var plain = new List<string>();
        var named = new Dictionary<string, string>();
        bool save = false, noHint = false;
        for (var i = 0; i < args.Count; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) plain.Add(args[i]);
            else if (args[i] == "--save-versions") save = true;
            else if (args[i] == "--no-hint") noHint = true;
            else if (!known.Contains(args[i]) || i + 1 == args.Count || !named.TryAdd(args[i], args[++i])) return null;
        }
        string? Named(string name) => named.GetValueOrDefault(name);

        if (plain.Count is < 3 or > 5) return null;
        if (Number(plain[2]) is not (>= 1 and <= SolverDefaults.MaxTimeLimitSeconds and var seconds)) return null;   // NFR-002
        if (plain.Count == 5 && Named("--workers") is not null) return null;
        if (Number(Named("--workers") ?? plain.ElementAtOrDefault(4) ?? "8") is not (>= 1 and var workers)) return null;
        int? generations = null;
        if (Named("--generations") is { } g && (generations = Number(g)) is not >= 1) return null;
        int? percent = null;
        // A version must hold every section of its term, so a smaller data set is never saved.
        if (Named("--sections") is { } p && ((percent = Number(p)) is not (>= 1 and <= 99) || save)) return null;

        // Seeds per solver (D-58), or one list for the solvers of --engines. Not both: that would be ambiguous.
        (string Solver, string? Seeds)[] lists;
        if (plain.Count == 3)
        {
            if (Named("--engines") is not null) return null;
            lists = [(BenchmarkRunner.CpSat, Named("--cpsat-seeds")), (BenchmarkRunner.Ga, Named("--ga-seeds"))];
        }
        else
        {
            if (Named("--cpsat-seeds") is not null || Named("--ga-seeds") is not null) return null;
            var engines = Named("--engines") ?? "both";
            if (engines is not ("both" or "cpsat" or "ga")) return null;
            lists = [(BenchmarkRunner.CpSat, engines is "ga" ? null : plain[3]), (BenchmarkRunner.Ga, engines is "cpsat" ? null : plain[3])];
        }
        var plan = new List<SolverSeeds>();
        foreach (var (solver, text) in lists)
        {
            if (text is null) continue;
            var seeds = text.Split(',').Select(Number).ToList();
            if (seeds.Contains(null) || seeds.Distinct().Count() != seeds.Count) return null;
            plan.Add(new SolverSeeds(solver, seeds.OfType<int>().ToList()));
        }
        return plan.Count == 0 ? null
            : new Arguments(plain[0], plain[1], seconds, plan, workers, Named("--out") ?? "benchmark-results", generations, save, noHint) { Percent = percent };
    }

    /// <summary>
    /// The results file without its extension. The name says which runs belong together, so the same command finds its own
    /// file again, and runs without a hint never continue a file of runs with one.
    /// </summary>
    public static string FileStem(Arguments a, string snapshot, string solverBuild) =>
        $"benchmark-{a.Seconds}s{(a.Generations is { } n ? $"-{n}gen" : "")}-{a.Workers}w{(a.Percent is { } p ? $"-{p}pct" : "")}{(a.NoHint ? "-nohint" : "")}-{snapshot}-{solverBuild}";

    private static int? Number(string s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;

    public static async Task<int> RunAsync(IServiceProvider services, IReadOnlyList<string> rawArgs)
    {
        if (rawArgs.Count > 0 && rawArgs[0] == "changes") return await ChangeTrialCommand.RunAsync(services, rawArgs.Skip(1).ToList());   // SC-013, D-59
        if (rawArgs.Count > 0 && rawArgs[0] == "time") return await TimeStudyCommand.RunAsync(services, rawArgs.Skip(1).ToList());   // RPT-009
        if (Parse(rawArgs) is not { } a) { Console.Error.WriteLine(Usage); return 2; }

        var factory = services.GetRequiredService<IDbContextFactory<TimetablingDbContext>>();
        int termId, templateId;
        ProblemInstance instance;
        Timetable? manual;
        await using (var db = await factory.CreateDbContextAsync())
        {
            if (await db.Terms.SingleOrDefaultAsync(t => t.Name == a.Term) is not { } term)
            { Console.Error.WriteLine($"Term not found: {a.Term}"); return 2; }
            if (await db.ConstraintTemplates.SingleOrDefaultAsync(t => t.Name == a.Template) is not { } template)
            { Console.Error.WriteLine($"Template not found: {a.Template}"); return 2; }
            (termId, templateId) = (term.Id, template.Id);
            var builder = new ProblemInstanceBuilder(db);
            instance = await builder.BuildAsync(termId, templateId);   // one snapshot for every run (NFR-006)
            var draft = await db.TimetableVersions.Where(v => v.TermId == termId && v.Origin == VersionOrigin.Import)
                .OrderBy(v => v.CreatedAt).FirstOrDefaultAsync();
            manual = draft is null ? null : await builder.LoadStartAsync(draft.Id);
        }

        var fullCount = instance.Sections.Count;
        var termLabel = a.Term;
        if (a.Percent is { } percent)
        {
            if (manual is null) { Console.Error.WriteLine("--sections needs the imported draft of the term."); return 2; }
            (instance, manual) = SizeSample.Take(instance, manual, percent);
            termLabel = $"{a.Term}, SYNTHETIC DATA SET with {instance.Sections.Count} of {fullCount} sections";
        }

        var options = new SolveOptions(a.Seconds, a.Workers) { Hint = a.NoHint ? null : manual, MaxGenerations = a.Generations };
        var manualMeasures = manual is null ? null
            : AcceptanceMeasures.From(instance, manual, Evaluator.Default().Evaluate(instance, manual));
        var labels = instance.Courses.ToDictionary(c => c.Id, c => c.Label);
        var header = new BenchmarkHeader(termLabel, a.Template, a.Plan, a.Seconds, a.Generations, a.Workers,
            // Equal = the same term, template, weights, data and manual draft (dataset version, NFR-010).
            RunInputs.Fingerprint(new { a.Term, a.Template, instance, manual }), SolverBuild(), instance.Sections.Count,
            Settings(instance, options.Hint is not null, a.Percent), instance.Sections.ToDictionary(s => s.Id, s => $"{labels[s.CourseId]} {s.Number}"));

        Directory.CreateDirectory(a.Folder);
        var file = Path.GetFullPath(Path.Combine(a.Folder, FileStem(a, header.Snapshot, header.SolverBuild)));
        IReadOnlyList<BenchmarkRun> earlier;
        try
        {
            earlier = await ReadAsync($"{file}.csv", header, id => instance.Rules[id].Weight ?? 0);
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            Console.Error.WriteLine($"Cannot continue from {file}.csv: {e.Message}. Nothing was changed. Move the file away to start again.");
            return 2;
        }
        // Earlier runs with seeds outside this command stay in the report: finished work is never dropped.
        var extra = earlier.Where(r => !a.Plan.Any(p => p.Solver == r.Solver && p.Seeds.Contains(r.Seed))).ToList();
        if (extra.Count > 0)
            header = header with
            {
                Plan = new[] { BenchmarkRunner.CpSat, BenchmarkRunner.Ga }
                    .Select(s => new SolverSeeds(s, [.. a.Plan.FirstOrDefault(p => p.Solver == s)?.Seeds ?? [], .. extra.Where(r => r.Solver == s).Select(r => r.Seed).Order()]))
                    .Where(p => p.Seeds.Count > 0).ToList(),
            };

        async Task WriteAsync(IReadOnlyList<BenchmarkRun> runs)
        {
            // BOM for the CSV, so Excel reads it as UTF-8.
            await ReplaceAsync($"{file}.csv", BenchmarkCsv.Write(header, manualMeasures, runs), new UTF8Encoding(true));
            await ReplaceAsync($"{file}.md", BenchmarkReport.Markdown(header, manualMeasures, runs, DateTimeOffset.Now), new UTF8Encoding(false));
        }

        // Ctrl+C: the run in progress is dropped (it had less time than the others), the finished ones are kept.
        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; cts.Cancel(); };
        Console.CancelKeyPress += onCancel;
        try
        {
            Console.WriteLine($"{termLabel}, template {a.Template}: {string.Join("; ", a.Plan.Select(p => $"{p.Solver} seeds {string.Join(", ", p.Seeds)}"))}; " +
                              $"limit {a.Seconds} s{(a.Generations is { } g ? $", GA {g} generations" : "")}, {a.Workers} workers{(options.Hint is null ? ", no hint" : "")}");
            Console.WriteLine($"Results: {file}.md and .csv");
            if (earlier.Count > 0) Console.WriteLine($"Continuing: {earlier.Count} finished runs found ({string.Join(", ", earlier.Select(r => $"{r.Solver} {r.Seed}"))}).");
            Console.WriteLine($"{a.Plan.Sum(p => p.Seeds.Count) - (earlier.Count - extra.Count)} runs to do.");
            await WriteAsync(earlier);   // a folder that cannot be written fails now, not after the first run
            var finished = await BenchmarkRunner.RunAsync(instance, options, a.Plan, earlier, Commit(), BenchmarkRunner.DefaultScheduler,
                async (run, result, runs) =>
                {
                    await WriteAsync(runs);
                    Console.WriteLine($"{DateTime.Now:HH:mm:ss} {run.Solver} seed {run.Seed}: " + (run.Measures is not { } m ? $"no timetable ({run.Status})"
                        : $"A1 {m.HardTotal}, A2 {m.DoubleBookings}, A3 {m.PreferredShare.ToString("P1", CultureInfo.InvariantCulture)}, A4 {m.SaturdayBreaches}, A5 {m.Unassigned}, " +
                          $"A6 {run.WallSeconds.ToString("F0", CultureInfo.InvariantCulture)} s, soft {m.SoftPenalty.ToString("N0", CultureInfo.InvariantCulture)}; {run.Engine}"));
                    if (!a.SaveVersions || result.Timetable is null) return;
                    await using var db = await factory.CreateDbContextAsync();
                    var version = await SolveCommand.SaveAsync(db, termId, templateId, a.NoHint ? $"{a.Template}, no hint" : a.Template, run.Solver, options with { Seed = run.Seed }, result, instance);
                    Console.WriteLine($"  saved version {version.Id}");
                }, cts.Token);
            if (!cts.IsCancellationRequested) return 0;
            Console.WriteLine($"Interrupted: {finished.Count} finished runs kept. Start the same command again to continue.");
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    /// <summary>
    /// Runs finished by an earlier start of the same command. A .tmp file is left when the CSV was open in another
    /// program (see <see cref="ReplaceAsync"/>); it counts when it is complete and holds more runs.
    /// </summary>
    private static async Task<IReadOnlyList<BenchmarkRun>> ReadAsync(string path, BenchmarkHeader header, Func<string, int> weight)
    {
        async Task<IReadOnlyList<BenchmarkRun>> One(string p)
        {
            // Shared access, so a file that is open in Excel can still be read.
            await using var stream = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return BenchmarkCsv.Read(await reader.ReadToEndAsync(), header, weight);
        }
        IReadOnlyList<BenchmarkRun> runs = File.Exists(path) ? await One(path) : [];
        if (!File.Exists(path + ".tmp")) return runs;
        try
        {
            var newer = await One(path + ".tmp");
            return newer.Count > runs.Count ? newer : runs;
        }
        catch (InvalidDataException) { return runs; }   // interrupted while writing; the real file is complete
    }

    /// <summary>Write next to the file, then replace it: an interruption never leaves a half-written report.</summary>
    private static async Task ReplaceAsync(string path, string text, Encoding encoding)
    {
        await File.WriteAllTextAsync(path + ".tmp", text, encoding);
        for (var attempt = 1; ; attempt++)
        {
            try { File.Move(path + ".tmp", path, overwrite: true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Open in Excel or held by OneDrive. The full content stays in the .tmp file and the next run tries again.
                if (attempt == 5) { Console.Error.WriteLine($"Could not replace {path} (open in another program?); newest results are in {path}.tmp"); return; }
                await Task.Delay(500);
            }
        }
    }

    private static string Version(Type t) => t.Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? t.Assembly.GetName().Version?.ToString() ?? "unknown";

    /// <summary>The commit this program was built from; the SDK puts it behind the '+' of the version.</summary>
    private static string Commit() => Version(typeof(BenchmarkCommand)).Split('+') is [_, var sha, ..] ? sha[..Math.Min(12, sha.Length)] : "unknown";

    /// <summary>
    /// Identifies the solver code and OR-Tools, so runs of two different algorithms never share a report. Hashes the
    /// compiled metadata and method bodies of the solver library. The module version ID is blanked out: it also covers
    /// debug data that changes with every commit, and an unrelated commit must not stop a benchmark from continuing.
    /// </summary>
    private static string SolverBuild()
    {
        using var pe = new PEReader(File.OpenRead(typeof(IScheduler).Assembly.Location));
        var metadata = pe.GetMetadata().GetContent().ToArray();
        var mvid = metadata.AsSpan().IndexOf(typeof(IScheduler).Module.ModuleVersionId.ToByteArray());
        if (mvid >= 0) metadata.AsSpan(mvid, 16).Clear();
        var reader = pe.GetMetadataReader();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(Version(typeof(Google.OrTools.Sat.CpModel))));
        hash.AppendData(metadata);
        foreach (var address in reader.MethodDefinitions.Select(m => reader.GetMethodDefinition(m).RelativeVirtualAddress).Where(a => a != 0))
            hash.AppendData(pe.GetMethodBody(address).GetILBytes() ?? []);
        return Convert.ToHexStringLower(hash.GetHashAndReset())[..8];
    }

    /// <summary>Versions, parameters and computer of the benchmark (NFR-010, FR-046).</summary>
    private static List<(string, string)> Settings(ProblemInstance instance, bool hinted, int? percent) =>
    [
        ("CP-SAT", $"Google.OrTools {Version(typeof(Google.OrTools.Sat.CpModel))}"),
        ("GA parameters", new GeneticParameters().ToString()),
        ("Start", hinted ? "both solvers get the imported manual draft as a hint" : "no hint: neither solver gets the manual draft"),
        .. percent is { } p ? new[] { ("Synthetic data set", $"about {p} % of the sections, with the instructors who teach them in the manual draft; all halls (NFR-003, RPT-010). The targets of A1–A6 are for the full term, so 'passed' says nothing here") } : [],
        ("Other data", $"{instance.Instructors.Count} instructors, {instance.Halls.Count} halls, {instance.ClashGroups.Count} clash groups"),
        ("Computer", $"{Environment.ProcessorCount} logical processors, {RuntimeInformation.OSDescription}, {RuntimeInformation.FrameworkDescription}"),
    ];
}
