using Microsoft.EntityFrameworkCore;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import;

namespace Timetabling.Api;

/// <summary>
/// Command-line import of the SourceData folder into the configured database (FR-020). Applies pending
/// migrations first, then prints the counts and the import-issues list for the administrator.
/// </summary>
public static class ImportCommand
{
    public static async Task<int> RunAsync(IServiceProvider services, string sourceDataDir)
    {
        if (!Directory.Exists(sourceDataDir))
        {
            Console.Error.WriteLine($"Folder not found: {sourceDataDir}");
            return 2;
        }
        var factory = services.GetRequiredService<IDbContextFactory<TimetablingDbContext>>();
        await using (var db = await factory.CreateDbContextAsync()) await db.Database.MigrateAsync();

        var report = await new SourceDataImporter(factory.CreateDbContext).ImportAsync(Path.GetFullPath(sourceDataDir));

        Console.WriteLine("Imported:");
        foreach (var (what, n) in report.Counts) Console.WriteLine($"  {what}: {n}");
        Console.WriteLine($"Import issues ({report.Issues.Count}):");
        foreach (var kind in report.Issues.GroupBy(i => i.Kind).OrderBy(g => g.Key))
        {
            Console.WriteLine($"  {kind.Key} ({kind.Count()})");
            foreach (var i in kind) Console.WriteLine($"    {i.Item}{(i.Source is null ? "" : $"  [{i.Source}]")}");
        }
        return 0;
    }
}
