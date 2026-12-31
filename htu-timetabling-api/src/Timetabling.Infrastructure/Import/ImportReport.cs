namespace Timetabling.Infrastructure.Import;

/// <summary>
/// One item for the administrator's import-issues list (FR-020, DATA-003). Unknown labels and names are
/// reported here, never guessed.
/// </summary>
public sealed record ImportIssue(string Kind, string Item, string? Source = null);

/// <summary>What an import did: counts per record type and the issues found.</summary>
public sealed class ImportReport
{
    public List<ImportIssue> Issues { get; } = [];
    public SortedDictionary<string, int> Counts { get; } = [];

    public void Issue(string kind, string item, string? source = null)
    {
        var issue = new ImportIssue(kind, item, source);
        if (!Issues.Contains(issue)) Issues.Add(issue);
    }

    public void Count(string what, int n = 1) => Counts[what] = Counts.GetValueOrDefault(what) + n;

    public void Merge(ImportReport other)
    {
        foreach (var i in other.Issues) Issue(i.Kind, i.Item, i.Source);
        foreach (var (k, v) in other.Counts) Count(k, v);
    }
}
