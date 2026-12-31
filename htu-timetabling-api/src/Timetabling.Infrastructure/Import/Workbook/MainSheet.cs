using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Timetabling.Infrastructure.Import.Reference;

namespace Timetabling.Infrastructure.Import.Workbook;

/// <summary>One filled timetable cell of sheet <c>Main</c>: a section in a hall, day pattern and slot.</summary>
public sealed record MainCell(
    string Pattern,
    string Hall,
    int Slot,
    string Raw,
    string Label,
    int Section,
    string? InstructorRaw,
    string? Instructor,
    int Row,
    string Address)
{
    /// <summary>Slots the meeting takes: 2 for a 3-hour block found in two consecutive cells (D-39, D-46).</summary>
    public int Length { get; init; } = 1;
    /// <summary>Set when the duplicate rule gave this cell a new section number (D-46).</summary>
    public int? RenumberedFrom { get; init; }
}

/// <summary>
/// Reads sheet <c>Main</c> of an HTU timetable workbook (excel-import skill). Port of <c>parse_main</c> in
/// <c>Benchmark/_build/build_benchmark.py</c>; keep both in step.
/// </summary>
public static partial class MainSheet
{
    /// <summary>Slot start times in the header row → slot index (D-03).</summary>
    private static readonly Dictionary<string, int> SlotStarts = new()
    {
        ["08:30"] = 1, ["10:00"] = 2, ["11:30"] = 3, ["13:00"] = 4, ["14:30"] = 5, ["16:00"] = 6,
    };

    [GeneratedRegex(@"^(.*?)\s*(\d+)?\s*(Su|MO|Th)?$")]
    private static partial Regex CellPattern();

    [GeneratedRegex(@"^(\d\d:\d\d)")]
    private static partial Regex SlotHeader();

    /// <summary>A label with its number is a few words; anything longer is not a timetable cell (an uploaded file can hold anything).</summary>
    private const int MaxCellText = 100;
    /// <summary>Technical bound that keeps renumbering (D-46) inside an int; not a rule about sections.</summary>
    private const int MaxSection = 9999;

    /// <summary>The course label of a cell text, without the section number and day suffix: "FoC 3" → "FoC".</summary>
    public static string LabelOf(string cell) => CellPattern().Match(cell).Groups[1].Value.Trim();

    public static List<MainCell> Read(IXLWorksheet ws, ImportReference reference, ImportReport report)
    {
        var used = ws.RangeUsed();
        if (used is null) return [];
        int lastRow = used.LastRow().RowNumber(), lastCol = used.LastColumn().ColumnNumber();

        // Header row: each slot column is followed by its instructor column.
        var slotColumns = new List<(int Col, int Slot)>();
        for (var c = 1; c <= lastCol; c++)
        {
            var m = SlotHeader().Match(ExcelText.Of(ws.Cell(1, c)));
            if (!m.Success) continue;
            if (SlotStarts.TryGetValue(m.Groups[1].Value, out var slot)) slotColumns.Add((c, slot));
            else report.Issue("Unknown slot", $"Header '{ExcelText.Of(ws.Cell(1, c))}'", $"Main!{ws.Cell(1, c).Address}");
        }

        var cells = new List<MainCell>();
        string? day = null;
        for (var r = 1; r <= lastRow; r++)
        {
            var a = ExcelText.Of(ws.Cell(r, 1)).Trim();
            if (a.Length > 0 && a != "Days") day = a;
            var hall = ExcelText.Of(ws.Cell(r, 2)).Trim();
            if (hall.Length == 0 || hall == "HALL" || day is null) continue;

            foreach (var (col, slot) in slotColumns)
            {
                var v = ExcelText.Of(ws.Cell(r, col)).Trim();
                if (v.Length == 0 || v == "Please Select") continue;
                if (v.Length > MaxCellText)
                {
                    report.Issue("Unreadable cell", $"'{v[..40]}…' is too long for a course label", $"Main!{ws.Cell(r, col).Address}");
                    continue;
                }
                var m = CellPattern().Match(v);
                var label = reference.CanonicalLabel(m.Groups[1].Value.Trim());
                var section = 1;   // no number = section 1
                if (m.Groups[2].Success && (!int.TryParse(m.Groups[2].Value, out section) || section > MaxSection))
                {
                    report.Issue("Unreadable cell", $"'{v}' has no usable section number", $"Main!{ws.Cell(r, col).Address}");
                    continue;
                }
                var instrRaw = ExcelText.Of(ws.Cell(r, col + 1)).Trim();
                cells.Add(new MainCell(day, hall, slot, v, label, section,
                    instrRaw.Length == 0 ? null : instrRaw, reference.CanonicalInstructor(instrRaw), r,
                    ws.Cell(r, col).Address.ToString()!));
            }
        }
        return cells;
    }

    /// <summary>
    /// D-46 duplicate rule (the D-41 benchmark rule, for every workbook). The same label and number in more than one cell is either
    /// <list type="bullet">
    /// <item>one 3-hour block: exactly two cells, same day pattern, consecutive slots, and the course group
    /// meets for two slots (D-39); the first cell gets <see cref="MainCell.Length"/> 2 and the second is dropped; or</item>
    /// <item>separate sections: every further cell gets the next free section number of that label.</item>
    /// </list>
    /// Cells are taken in sheet order, Saturday patterns last, then by slot (same order as the Python reference).
    /// </summary>
    public static List<MainCell> ApplyDuplicateRule(List<MainCell> cells, Func<string, int?> meetingSlots, ImportReport report)
    {
        var maxSection = cells.GroupBy(c => c.Label).ToDictionary(g => g.Key, g => g.Max(c => c.Section));
        var result = cells.ToList();

        foreach (var dup in cells.GroupBy(c => (c.Label, c.Section)).Where(g => g.Count() > 1))
        {
            var ordered = dup.OrderBy(c => c.Pattern.StartsWith("SAT", StringComparison.OrdinalIgnoreCase)).ThenBy(c => c.Slot).ToList();
            var where = string.Join("; ", ordered.Select(c => $"{c.Pattern} slot {c.Slot} {c.Hall} ({c.Address})"));
            if (ordered.Count == 2 && meetingSlots(dup.Key.Label) == 2
                && ordered[0].Pattern == ordered[1].Pattern
                && ordered[1].Slot == ordered[0].Slot + 1)
            {
                result[result.IndexOf(ordered[0])] = ordered[0] with { Length = 2 };
                result.Remove(ordered[1]);
                report.Issue("Same section in two cells", $"{dup.Key.Label} {dup.Key.Section}: {where}",
                    "Imported as one section with a 3-hour block (D-46)");
                continue;
            }
            foreach (var extra in ordered.Skip(1))
            {
                var number = ++maxSection[dup.Key.Label];
                result[result.IndexOf(extra)] = extra with { Section = number, RenumberedFrom = extra.Section };
            }
            report.Issue("Same section in two cells", $"{dup.Key.Label} {dup.Key.Section}: {where}",
                "Imported as separate sections; later cells renumbered to the next free number (D-46)");
        }
        return result;
    }
}

internal static class ExcelText
{
    /// <summary>Cached cell value as text (the workbooks are read with cached values, never recalculated).</summary>
    public static string Of(IXLCell cell)
    {
        var v = cell.CachedValue;
        return v.IsBlank ? "" : v.IsText ? v.GetText() : v.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
