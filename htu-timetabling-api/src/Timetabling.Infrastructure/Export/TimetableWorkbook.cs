using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Timetabling.Domain;

namespace Timetabling.Infrastructure.Export;

/// <summary>
/// Writes a timetable version as an Excel workbook (FR-047, RPT-013, D-30, D-43). Sheets:
/// <list type="bullet">
/// <item><c>Main</c>: the hall view, laid out like sheet <c>Main</c> of the university workbooks so that
/// <see cref="Import.Workbook.MainSheet"/> reads it back: one block per day pattern, halls as rows, each slot column
/// followed by its instructor column, cells like "FoC 3". TA columns are left out (TAs are out of scope). A placeholder is shown
/// only if it has a hall (HC-029); a Bootcamp session has its day in the cell, e.g. "Camp 1 (TUE)" (HC-027).</item>
/// <item><c>Sections</c>: one row per section with times, hall, instructor and locks (HC-014, FR-035).</item>
/// <item><c>Instructors</c>: the instructor view, one row per section, grouped by instructor; without placeholders (HC-029).</item>
/// <item><c>Programs</c>: the program view, by clash group (program × plan × year level, D-15, D-44).</item>
/// <item><c>Evaluation</c>: the shared evaluator's verdict (NFR-006): hard violations by rule ID (RPT-001), soft scores
/// (RPT-002) and unassigned sections (FR-058, RPT-007).</item>
/// </list>
/// Layout choices the spec leaves open are recorded in DEVELOPMENT_LOG.md (2026-12-14, Excel export).
/// </summary>
public static partial class TimetableWorkbook
{
    /// <summary>Row label for sections without a hall (online, HC-028) in sheet Main.</summary>
    public const string NoHall = "No hall";
    public const string Unassigned = "(unassigned)";
    /// <summary>Instructor of a placeholder (HC-029): nobody is missing, another school teaches it.</summary>
    public const string OtherSchool = "(other school)";
    private const int BlankRowsBetweenBlocks = 2;   // as in the university workbook (blocks at rows 1, 16, 31)

    private static readonly XLColor HeaderFill = XLColor.FromHtml("#D9D9D9");

    public static XLWorkbook Build(ExportData data)
    {
        var wb = new XLWorkbook();
        wb.Properties.Title = $"{data.TermName} – {data.VersionName}";
        wb.Properties.Subject = "Timetable export";
        wb.Properties.Created = data.ExportedAt.UtcDateTime;

        var order = data.Patterns.Select((p, i) => (p, i)).ToDictionary(x => x.p, x => x.i);
        var rows = data.Rows
            .OrderBy(r => r.Label, StringComparer.Ordinal).ThenBy(r => r.Section)
            .ToList();

        WriteMain(wb.AddWorksheet("Main"), data);
        WriteSections(wb.AddWorksheet("Sections"), data, rows);
        WriteInstructors(wb.AddWorksheet("Instructors"), data, rows.Where(r => !r.IsPlaceholder)
            .OrderBy(r => r.Instructor is null).ThenBy(r => r.Instructor, StringComparer.Ordinal)
            .ThenBy(r => order.GetValueOrDefault(r.Pattern, int.MaxValue)).ThenBy(r => r.StartSlot).ToList());
        WritePrograms(wb.AddWorksheet("Programs"), data);
        WriteEvaluation(wb.AddWorksheet("Evaluation"), data);
        return wb;
    }

    public static byte[] ToBytes(ExportData data)
    {
        using var wb = Build(data);
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>Cell text in sheet Main, e.g. "FoC 3". The number is always written, also for section 1.</summary>
    public static string CellText(string label, int section) => $"{label} {section}";

    /// <summary>"08:30-10:00", or "08:30-11:30" for a 3-hour block.</summary>
    public static string Time(ExportData data, int startSlot, int length)
    {
        var last = startSlot + length - 1;
        if (startSlot < 1 || last > data.Slots.Count) return $"slot {startSlot}";
        return $"{data.Slots[startSlot - 1].Start:HH\\:mm}-{data.Slots[last - 1].End:HH\\:mm}";
    }

    /// <summary>The time of a section; for Bootcamp with its session, e.g. "08:30-11:30, TUE 14:30-16:00" (HC-027).</summary>
    internal static string Time(ExportData data, ExportRow r) =>
        Time(data, r.StartSlot, r.Length) + (r.Session is { } s ? $", {s.Day} {Time(data, s.Slot, 1)}" : "");

    internal static string Teacher(ExportRow r) => r.Instructor ?? (r.IsPlaceholder ? OtherSchool : Unassigned);

    /// <summary>
    /// What sheet Main shows: every SCI section, and placeholders with a hall, because the hall is taken (HC-002). Placeholders
    /// without a hall use none of SCI's halls and are left out. A Bootcamp becomes several entries: its 3-hour blocks and its session.
    /// </summary>
    private static List<HallEntry> MainEntries(ExportData data) =>
        data.Rows.Where(r => !r.IsPlaceholder || r.Hall is not null).SelectMany(r =>
        {
            var text = CellText(r.Label, r.Section);
            return r.Session is { } s
                ? s.BlockPatterns
                    .Select(b => new HallEntry(b.Pattern, r.Hall, r.StartSlot, r.Length, b.Days is null ? text : $"{text} ({b.Days})", r))
                    .Append(new HallEntry(s.SessionPattern, r.Hall, s.Slot, 1, $"{text} ({s.Day})", r))
                : (IEnumerable<HallEntry>)[new HallEntry(r.Pattern, r.Hall, r.StartSlot, r.Length, text, r)];
        }).ToList();

    /// <summary>One entry of the hall view: a section in the block of its day pattern.</summary>
    internal sealed record HallEntry(string Pattern, string? Hall, int Start, int Length, string Text, ExportRow Section);

    /// <summary>One hall of a block and its rows ("lanes"); an entry fills <c>Length</c> slots of its lane.</summary>
    internal sealed record HallLanes(string Label, List<List<HallEntry>> Lanes);

    /// <summary>
    /// The halls of a block of the hall view, for sheet Main and for the PDF (FR-047): every hall of the list, then the
    /// sections without a hall, then a hall that is used in the version but not in the list. A hall normally needs one lane.
    /// Two sections in the same hall and slot (an HC-002 breach in an edited version) each keep their own cell: the hall
    /// gets a further lane, so nothing is hidden.
    /// </summary>
    internal static List<HallLanes> HallView(ExportData data, string pattern)
    {
        var inPattern = MainEntries(data).Where(r => r.Pattern == pattern).ToList();
        var halls = data.Halls.Select(h => (Code: (string?)h, Label: h)).ToList();
        if (inPattern.Any(r => r.Hall is null)) halls.Add((null, NoHall));
        halls.AddRange(inPattern.Select(r => r.Hall).OfType<string>().Distinct().Where(h => !data.Halls.Contains(h))
            .Order(StringComparer.Ordinal).Select(h => ((string?)h, h)));
        return halls.Select(hall =>
        {
            var lanes = new List<List<HallEntry>>();
            foreach (var r in inPattern.Where(r => r.Hall == hall.Code).OrderBy(r => r.Start)
                         .ThenBy(r => r.Section.Label, StringComparer.Ordinal).ThenBy(r => r.Section.Section))
            {
                var lane = lanes.Find(l => l.All(o => o.Start + Math.Max(1, o.Length) <= r.Start || r.Start + Math.Max(1, r.Length) <= o.Start));
                if (lane is null) lanes.Add(lane = []);
                lane.Add(r);
            }
            if (lanes.Count == 0) lanes.Add([]);
            return new HallLanes(hall.Label, lanes);
        }).ToList();
    }

    public static string FileName(ExportData data)
    {
        return $"{SafeFileName($"{data.TermName} {data.VersionName} {JordanTime.Text(data.ExportedAt, "yyyy-MM-dd HHmm")}")}.xlsx";
    }

    internal static string SafeFileName(string name) => UnsafeFileChars().Replace(name, "-");

    [GeneratedRegex(@"[\\/:*?""<>|\x00-\x1F]")]
    private static partial Regex UnsafeFileChars();

    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z])")]
    private static partial Regex WordBreak();

    internal static string Words<T>(T value) where T : struct, Enum => WordBreak().Replace(value.ToString(), " ");

    internal static string[] LabelLines(ExportData d) =>
    [
        $"Term: {d.TermName}",
        $"Version: {d.VersionName}",
        $"Origin: {Words(d.Origin)}   Status: {Words(d.Status)}   Created: {JordanTime.Labelled(d.CreatedAt)}",
        $"Exported: {JordanTime.Labelled(d.ExportedAt)}",
    ];

    // ---- Main: the hall view ----------------------------------------------------------------------------------

    private static void WriteMain(IXLWorksheet ws, ExportData data)
    {
        var slotCount = data.Slots.Count;
        int SlotCol(int slot) => 3 + 2 * (slot - 1);
        var lastCol = SlotCol(slotCount) + 1;

        var row = 1;
        foreach (var pattern in data.Patterns)
        {
            // Header row, as in the university workbook: Days | HALL | 08:30-10:00 | Instructor | …
            ws.Cell(row, 1).Value = "Days";
            ws.Cell(row, 2).Value = "HALL";
            for (var s = 1; s <= slotCount; s++)
            {
                ws.Cell(row, SlotCol(s)).Value = Time(data, s, 1);
                ws.Cell(row, SlotCol(s) + 1).Value = "Instructor";
            }
            StyleHeader(ws.Range(row, 1, row, lastCol));
            row++;

            var first = row;
            foreach (var hall in HallView(data, pattern))
            foreach (var lane in hall.Lanes)
            {
                ws.Cell(row, 2).Value = hall.Label;
                foreach (var e in lane)
                    for (var s = e.Start; s < e.Start + Math.Max(1, e.Length); s++)
                    {
                        if (s < 1 || s > slotCount) continue;
                        // A 3-hour block fills both slot cells, as in the university workbook (D-39, D-46).
                        ws.Cell(row, SlotCol(s)).Value = e.Text;
                        if (e.Section.Instructor is { } instructor) ws.Cell(row, SlotCol(s) + 1).Value = instructor;
                    }
                row++;
            }

            var block = ws.Range(first, 1, row - 1, 1);
            ws.Cell(first, 1).Value = pattern;
            if (row - 1 > first) block.Merge();
            block.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            block.Style.Font.Bold = true;
            ws.Range(first, 2, row - 1, 2).Style.Font.Bold = true;
            ws.Range(first - 1, 1, row - 1, lastCol).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            ws.Range(first - 1, 1, row - 1, lastCol).Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            row += BlankRowsBetweenBlocks;
        }

        // The label goes under the grid (row 1 must stay the header row that the import reads).
        foreach (var line in LabelLines(data)) ws.Cell(row++, 1).Value = line;

        ws.Column(1).Width = 12;
        ws.Column(2).Width = 10;
        for (var s = 1; s <= slotCount; s++) { ws.Column(SlotCol(s)).Width = 16; ws.Column(SlotCol(s) + 1).Width = 22; }
        ws.SheetView.FreezeRows(1);
        ws.SheetView.FreezeColumns(2);
    }

    // ---- List sheets -------------------------------------------------------------------------------------------

    /// <summary>Writes the label lines and a table header; returns the first data row.</summary>
    private static int StartTable(IXLWorksheet ws, ExportData data, string title, params string[] headers)
    {
        var row = 1;
        ws.Cell(row++, 1).Value = title;
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 13;
        foreach (var line in LabelLines(data)) ws.Cell(row++, 1).Value = line;
        row++;
        WriteHeader(ws, row, headers);
        ws.SheetView.FreezeRows(row);
        return row + 1;
    }

    private static void WriteHeader(IXLWorksheet ws, int row, string[] headers)
    {
        for (var c = 0; c < headers.Length; c++) ws.Cell(row, c + 1).Value = headers[c];
        StyleHeader(ws.Range(row, 1, row, headers.Length));
    }

    private static void FinishTable(IXLWorksheet ws, int headerRow, int lastRow, int[] widths)
    {
        if (lastRow > headerRow) ws.Range(headerRow, 1, lastRow, widths.Length).SetAutoFilter();
        for (var c = 0; c < widths.Length; c++) ws.Column(c + 1).Width = widths[c];
    }

    private static void WriteSections(IXLWorksheet ws, ExportData data, List<ExportRow> rows)
    {
        var row = StartTable(ws, data, "Sections",
            "Course", "Title", "Codes", "Section", "Days", "Slot", "Time", "Hall", "Instructor", "Rank",
            "Lock time", "Lock hall", "Lock instructor", "Source cell");
        var header = row - 1;
        foreach (var r in rows)
        {
            Set(ws, row, r.Label, r.Title, r.Codes, r.Section, r.Pattern, r.StartSlot, Time(data, r),
                r.Hall ?? NoHall, Teacher(r), r.Rank is { } k ? Words(k) : "",
                YesNo(r.LockTime), YesNo(r.LockHall), YesNo(r.LockInstructor), r.Source ?? "");
            row++;
        }
        FinishTable(ws, header, row - 1, [12, 40, 24, 8, 11, 6, 13, 10, 24, 20, 9, 9, 13, 30]);
    }

    private static void WriteInstructors(IXLWorksheet ws, ExportData data, List<ExportRow> rows)
    {
        var row = StartTable(ws, data, "Instructors",
            "Instructor", "Rank", "Course", "Title", "Section", "Days", "Time", "Hall", "Sections taught", "Courses taught");
        var header = row - 1;
        var load = rows.Where(r => r.Instructor is not null).GroupBy(r => r.Instructor!)
            .ToDictionary(g => g.Key, g => (Sections: g.Count(), Courses: g.Select(r => r.Label).Distinct().Count()));
        foreach (var r in rows)
        {
            var (sections, courses) = r.Instructor is null ? (0, 0) : load[r.Instructor];
            Set(ws, row, r.Instructor ?? Unassigned, r.Rank is { } k ? Words(k) : "", r.Label, r.Title, r.Section, r.Pattern,
                Time(data, r.StartSlot, r.Length), r.Hall ?? NoHall,
                r.Instructor is null ? "" : sections, r.Instructor is null ? "" : courses);
            row++;
        }
        FinishTable(ws, header, row - 1, [24, 20, 12, 40, 8, 11, 13, 10, 15, 15]);
    }

    private static void WritePrograms(IXLWorksheet ws, ExportData data)
    {
        var row = StartTable(ws, data, "Programs (clash groups: program × plan × year level)",
            "Clash group", "Program", "Plan", "Year", "Course", "Title", "Section", "Days", "Time", "Hall", "Instructor");
        var header = row - 1;
        var byId = data.Rows.ToDictionary(r => r.SectionId);
        foreach (var p in data.Programs.Where(p => byId.ContainsKey(p.SectionId))
                     .Select(p => (p, r: byId[p.SectionId]))
                     .OrderBy(x => x.p.Group, StringComparer.Ordinal).ThenBy(x => x.r.Label, StringComparer.Ordinal).ThenBy(x => x.r.Section))
        {
            Set(ws, row, p.p.Group, p.p.Program.ToString(), (int)p.p.Plan, p.p.YearLevel, p.r.Label, p.r.Title, p.r.Section,
                p.r.Pattern, Time(data, p.r), p.r.Hall ?? NoHall, Teacher(p.r));
            row++;
        }
        FinishTable(ws, header, row - 1, [16, 9, 7, 6, 12, 40, 8, 11, 13, 10, 24]);
    }

    // ---- Evaluation --------------------------------------------------------------------------------------------

    private static void WriteEvaluation(IXLWorksheet ws, ExportData data)
    {
        var row = 1;
        ws.Cell(row++, 1).Value = "Evaluation (shared evaluator)";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 13;
        foreach (var line in LabelLines(data)) ws.Cell(row++, 1).Value = line;
        row++;
        ws.Column(1).Width = 18;
        ws.Column(2).Width = 70;
        ws.Column(3).Width = 30;
        ws.Column(4).Width = 22;
        ws.Column(5).Width = 10;
        ws.Column(6).Width = 10;

        if (data.Evaluation is not { } e)
        {
            ws.Cell(row, 1).Value = "No evaluation: the term has no constraint template.";
            return;
        }
        var r = e.Result;
        string Sections(IEnumerable<int> ids) => string.Join(", ", ids.Select(id => e.SectionNames.GetValueOrDefault(id, $"#{id}")));

        row = Title(ws, row, "Summary");
        foreach (var (k, v) in new (string, XLCellValue)[]
                 {
                     ("Template", e.TemplateName),
                     ("Feasible", r.IsFeasible ? "Yes" : "No"),
                     ("Hard violations", r.HardViolations.Count),
                     ("Soft penalty", r.SoftPenalty),
                     ("Unassigned sections", r.UnassignedSectionIds.Count),
                 })
        {
            ws.Cell(row, 1).Value = k;
            ws.Cell(row, 1).Style.Font.Bold = true;
            ws.Cell(row++, 2).Value = v;
        }
        row++;

        // RPT-001: hard violations by rule.
        row = Title(ws, row, "Hard violations by rule");
        WriteHeader(ws, row++, ["Rule", "Violations"]);
        foreach (var g in r.HardViolations.GroupBy(v => v.RuleId).OrderBy(g => g.Key, StringComparer.Ordinal))
            Set(ws, row++, g.Key, g.Count());
        if (r.HardViolations.Count == 0) ws.Cell(row++, 1).Value = "None";
        row++;

        row = Title(ws, row, "Hard violations");
        row = WriteViolations(ws, row, r.HardViolations, e, Sections);
        row++;

        // RPT-002: soft penalty by goal with the template's weights (D-26).
        row = Title(ws, row, "Soft scores");
        WriteHeader(ws, row++, ["Goal", "Weight", "Units", "Penalty"]);
        foreach (var s in r.SoftScores.OrderBy(s => s.RuleId, StringComparer.Ordinal))
            Set(ws, row++, s.RuleId, s.Weight, s.Units, s.Penalty);
        Set(ws, row, "Total", "", "", r.SoftPenalty);
        ws.Row(row++).Style.Font.Bold = true;
        row++;

        row = Title(ws, row, "Soft violations");
        row = WriteViolations(ws, row, r.SoftViolations, e, Sections);
        row++;

        // FR-058, RPT-007: sections without an instructor.
        row = Title(ws, row, "Unassigned sections");
        WriteHeader(ws, row++, ["Section"]);
        foreach (var id in r.UnassignedSectionIds.OrderBy(id => e.SectionNames.GetValueOrDefault(id, ""), StringComparer.Ordinal))
            Set(ws, row++, e.SectionNames.GetValueOrDefault(id, $"#{id}"));
        if (r.UnassignedSectionIds.Count == 0) ws.Cell(row, 1).Value = "None";
    }

    private static int WriteViolations(IXLWorksheet ws, int row, IReadOnlyList<Solver.Evaluation.Violation> violations,
        ExportEvaluation e, Func<IEnumerable<int>, string> sections)
    {
        WriteHeader(ws, row++, ["Rule", "Message", "Sections", "Instructor", "Hall", "Units"]);
        foreach (var v in violations.OrderBy(v => v.RuleId, StringComparer.Ordinal))
            Set(ws, row++, v.RuleId, v.Message, sections(v.SectionIds),
                v.InstructorId is { } i ? e.InstructorNames.GetValueOrDefault(i, $"#{i}") : "",
                v.HallId is { } h ? e.HallNames.GetValueOrDefault(h, $"#{h}") : "", v.Units);
        if (violations.Count == 0) ws.Cell(row++, 1).Value = "None";
        return row;
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    private static int Title(IXLWorksheet ws, int row, string title)
    {
        ws.Cell(row, 1).Value = title;
        ws.Cell(row, 1).Style.Font.Bold = true;
        ws.Cell(row, 1).Style.Font.FontSize = 12;
        return row + 1;
    }

    private static void StyleHeader(IXLRange range)
    {
        range.Style.Font.Bold = true;
        range.Style.Fill.BackgroundColor = HeaderFill;
    }

    private static string YesNo(bool b) => b ? "Yes" : "No";

    private static void Set(IXLWorksheet ws, int row, params XLCellValue[] values)
    {
        for (var c = 0; c < values.Length; c++) ws.Cell(row, c + 1).Value = values[c];
    }
}
