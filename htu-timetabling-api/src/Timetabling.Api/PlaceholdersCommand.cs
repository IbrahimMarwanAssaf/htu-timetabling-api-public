using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import.Placeholders;

namespace Timetabling.Api;

/// <summary>
/// Enters placeholder events of other schools (HC-027, HC-029, FR-056); D-43: as data, not through a screen:
/// <c>dotnet run --project src/Timetabling.Api -- placeholders "&lt;term&gt;" &lt;file.json&gt; [--replace] [--allow-sample]</c>.
/// Format and an example: <c>docs/placeholders.md</c>.
/// </summary>
public static class PlaceholdersCommand
{
    private const string Usage = "Usage: placeholders \"<term>\" <file.json> [--replace] [--allow-sample]";

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter? output = null, CancellationToken ct = default)
    {
        var console = output ?? Console.Out;
        int Fail(params IEnumerable<string> lines)
        {
            foreach (var l in lines) console.WriteLine(l);
            return 2;
        }

        var flags = args.Where(a => a.StartsWith("--", StringComparison.Ordinal)).ToHashSet();
        if (args.Except(flags).ToList() is not [var termName, var path] || flags.Except(["--replace", "--allow-sample"]).Any()) return Fail(Usage);
        if (!File.Exists(path)) return Fail($"File not found: {path}");

        PlaceholderFile file;
        try { file = PlaceholderFile.Parse(await File.ReadAllTextAsync(path, ct)); }
        catch (JsonException e) { return Fail($"The file can't be read: {e.Message}", "See docs/placeholders.md for the format."); }
        if (file.SampleData && !flags.Contains("--allow-sample"))
            return Fail("This file is marked as sample data. It is not entered into a real term; use --allow-sample only for a trial database.");

        await using var db = await services.GetRequiredService<IDbContextFactory<TimetablingDbContext>>().CreateDbContextAsync(ct);
        if (await db.Terms.SingleOrDefaultAsync(t => t.Name == termName, ct) is not { } term)
            return Fail($"There is no term '{termName}'. Terms: {string.Join(", ", await db.Terms.OrderBy(t => t.Id).Select(t => t.Name).ToListAsync(ct))}");
        try
        {
            var report = await new PlaceholderImporter(db).ImportAsync(term, file, Path.GetFileName(path), flags.Contains("--replace"), ct);
            console.WriteLine($"Placeholders of {term.Name}:");
            if (report.Counts.Count == 0) console.WriteLine("  nothing to add");
            foreach (var (what, n) in report.Counts) console.WriteLine($"  {what}: {n}");
            foreach (var i in report.Issues) console.WriteLine($"  {i.Kind}: {i.Item}");
            return 0;
        }
        catch (PlaceholderFileException e) { return Fail(["Nothing was entered, because of these problems:", .. e.Problems.Select(p => $"  {p}")]); }
    }
}
