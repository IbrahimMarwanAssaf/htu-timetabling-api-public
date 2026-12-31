using Microsoft.EntityFrameworkCore;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Import.Placeholders;

namespace Timetabling.Api;

/// <summary>
/// D-79: a separate copy of a Fall term with the other schools' courses of the study plans as placeholders (HC-029, D-09 b,
/// D-06), their number of sections estimated, their times proposed by the system:
/// <c>dotnet run --project src/Timetabling.Api -- add-placeholder-estimate ["&lt;source term&gt;"] ["&lt;new term&gt;"] [--dry-run | --rebuild]</c>.
/// Defaults: "Fall 2026/27" and "Fall 2026/27 with other schools (estimate)". The source term is only read. Safe to run
/// again: an existing copy is kept and the placeholder file only adds what is missing (D-52). <c>--rebuild</c> deletes the
/// existing copy (only what belongs to that term) and makes it again, e.g. after the estimate rule changed (spec v1.31).
/// </summary>
public static class PlaceholderEstimateCommand
{
    public const string DefaultSource = "Fall 2026/27";
    public const string DefaultTarget = "Fall 2026/27 with other schools (estimate)";
    public const string FileName = "add-placeholder-estimate (D-79)";
    private const string Usage = "Usage: add-placeholder-estimate [\"<source term>\"] [\"<new term>\"] [--dry-run | --rebuild]";

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter? output = null, CancellationToken ct = default)
    {
        var console = output ?? Console.Out;
        int Fail(params IEnumerable<string> lines)
        {
            foreach (var l in lines) console.WriteLine(l);
            return 2;
        }

        var flags = args.Where(a => a.StartsWith("--", StringComparison.Ordinal)).ToHashSet();
        var names = args.Where(a => !flags.Contains(a)).ToList();   // not Except: it would merge two equal names
        if (names.Count > 2 || flags.Except(["--dry-run", "--rebuild"]).Any() || flags.Count > 1) return Fail(Usage);
        var sourceName = names.ElementAtOrDefault(0) ?? DefaultSource;
        var targetName = names.ElementAtOrDefault(1) ?? DefaultTarget;
        if (string.Equals(sourceName.Trim(), targetName.Trim(), StringComparison.OrdinalIgnoreCase))
            return Fail("The copy needs another name than the source term: the source term is never changed (D-79).");

        await using var db = await services.GetRequiredService<IDbContextFactory<TimetablingDbContext>>().CreateDbContextAsync(ct);
        if (await db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Name == sourceName, ct) is not { } source)
            return Fail($"There is no term '{sourceName}'.");
        var courses = PlaceholderEstimator.Fall2026;
        if (PlaceholderEstimator.NotActive(courses, source).ToList() is { Count: > 0 } inactive)
            return Fail([$"The course list of D-79 was derived for the Fall semester of Fall 2026/27; in {source.Name} these plan semesters are not taught:",
                         .. inactive.Select(c => $"  {c.Label}: {c.Plan:D} plan {c.Semester}")]);

        var estimates = await new PlaceholderEstimator(db).EstimateAsync(source, courses, ct);
        console.WriteLine($"Estimate (D-79) from {source.Name}:");
        foreach (var e in estimates)
            console.WriteLine($"  {e.Course.Label,-24} {e.Course.Code,-9} {string.Join("/", e.Course.Programs)} Y{e.Course.YearLevel} ({e.Course.Plan:D} plan {e.Course.Semester}): " +
                              (e.Problem ?? $"{e.Sections} sections; {string.Join("; ", e.Steps)}"));
        if (estimates.Where(e => e.Problem is not null).ToList() is { Count: > 0 } open)
            return Fail($"Nothing was written: {open.Count} course(s) can't be estimated by the D-79 rule.");
        if (flags.Contains("--dry-run")) { console.WriteLine("Dry run: nothing was written."); return 0; }

        var target = await db.Terms.SingleOrDefaultAsync(t => t.Name == targetName, ct);
        if (target is not null && flags.Contains("--rebuild"))
        {
            try { await new TermCopier(db).DeleteCopyAsync(target, source, ct); }
            catch (InvalidOperationException e) { return Fail($"Nothing was changed: {e.Message}"); }
            db.ChangeTracker.Clear();
            console.WriteLine($"Deleted the earlier copy {target.Name} (term {target.Id}) with its versions and runs; it is made again.");
            target = null;
        }
        if (target is null)
        {
            var copy = await new TermCopier(db).CopyAsync(source, targetName, ct);
            target = copy.Term;
            console.WriteLine($"Copied {source.Name} to {target.Name}: {copy.Offerings} courses, {copy.Sections} sections, {copy.Preferences} form answers, " +
                              $"{copy.Unavailabilities} unavailable times, {copy.Eligibilities} term eligibility entries, {copy.Removals} removals, " +
                              $"{copy.Versions} imported draft(s) with {copy.Assignments} assignments.");
        }
        else if (target.Kind != source.Kind || target.AcademicYearStart != source.AcademicYearStart)
            return Fail($"'{target.Name}' exists, but it is not a {source.Kind} {source.AcademicYearStart} term; choose another name.");
        else console.WriteLine($"{target.Name} exists already: it is kept, and only missing placeholders are added.");

        try
        {
            var report = await new PlaceholderImporter(db).ImportAsync(target, PlaceholderEstimator.ToFile(estimates), FileName, replace: false, ct);
            console.WriteLine($"Placeholders of {target.Name}:");
            if (report.Counts.Count == 0) console.WriteLine("  nothing to add");
            foreach (var (what, n) in report.Counts) console.WriteLine($"  {what}: {n}");
            foreach (var i in report.Issues) console.WriteLine($"  {i.Kind}: {i.Item}");
            return 0;
        }
        catch (PlaceholderFileException e)
        {
            return Fail([$"No placeholders were entered in {target.Name}, because of these problems:", .. e.Problems.Select(p => $"  {p}")]);
        }
    }
}
