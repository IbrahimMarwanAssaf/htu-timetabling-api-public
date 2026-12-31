using ClosedXML.Excel;
using Timetabling.Domain;
using Timetabling.Infrastructure.Import.Reference;

namespace Timetabling.Infrastructure.Import.Workbook;

/// <summary>
/// Ranks from sheet <c>Data</c>, columns F–K (spec §12.4, D-21), with the §12.5 starting ranks on top.
/// </summary>
public static class RankSheet
{
    private static readonly (int Col, Rank Rank)[] Columns =
    [
        (6, Rank.Professor),
        // Column G is one list for Associate and Assistant Professors: imported as Assistant Professor (D-45; same limits, D-21).
        (7, Rank.AssistantProfessor),
        (8, Rank.ProfessorOfPractice),
        (9, Rank.Lecturer),
        (10, Rank.Instructor),
        (11, Rank.AssistantInstructor),
    ];

    /// <summary>Ranks from the Data sheet of a workbook file (the planned term's workbook, spec §12.5).</summary>
    public static Dictionary<string, Rank> ReadFile(string path, ImportReference reference, ImportReport report)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var wb = new XLWorkbook(stream);
        return Read(wb.Worksheet("Data"), reference, report);
    }

    public static Dictionary<string, Rank> Read(IXLWorksheet ws, ImportReference reference, ImportReport report)
    {
        var titles = reference.CourseGroups.SelectMany(g => new[] { g.Label, g.Title })
            .Select(Normalise).ToHashSet();
        var ranks = new Dictionary<string, Rank>();
        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
        var combined = 0;

        for (var r = 2; r <= lastRow; r++)
        {
            foreach (var (col, rank) in Columns)
            {
                var raw = ExcelText.Of(ws.Cell(r, col));
                var name = reference.CanonicalInstructor(raw);
                if (name is null) continue;
                if (titles.Contains(Normalise(name)))
                {
                    // A course name typed into the rank list by mistake (excel-import skill: Data!F2).
                    report.Issue("Course name in a rank list", $"'{raw.Trim()}'", $"Data!{ws.Cell(r, col).Address}");
                    continue;
                }
                ranks[name] = rank;
                if (col == 7) combined++;
            }
        }

        // §12.5 starting ranks replace the workbook rank (e.g. a name spelled differently in column G, D-37).
        foreach (var (name, rank) in reference.InitialRanks) ranks[name] = rank;

        if (combined > 0)
            report.Issue("Rank to check", $"{combined} names in Data!G (Associate and Assistant Professors)",
                "Imported as Assistant Professor (D-45, same limits as D-21); correct individual ranks on the instructor screen (FR-051)");
        return ranks;
    }

    private static string Normalise(string s) =>
        string.Join(' ', s.Replace("&", "and").ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
