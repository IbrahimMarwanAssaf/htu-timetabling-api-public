using static Timetabling.Infrastructure.Export.PdfReport;

namespace Timetabling.Infrastructure.Export;

/// <summary>
/// The PDF exports (FR-047, RPT-013, D-83), A4 landscape. The full one, for the administrator and the Dean, has the three
/// views of the workbook: halls (one grid per day pattern), instructors, and programs (clash groups, D-15, D-44). It has no
/// evaluation, ranks or locks: those are in the workbook. The reduced one has one list with the columns of
/// <see cref="PublishedTimetable"/> (D-57, D-77).
/// </summary>
public static class TimetablePdf
{
    public static string FileName(ExportData data) => Path.ChangeExtension(TimetableWorkbook.FileName(data), null) + ".pdf";

    /// <summary>The full PDF of a version.</summary>
    public static byte[] ToBytes(ExportData data)
    {
        using var pdf = new PdfReport($"{data.TermName} - {data.VersionName}",
            string.Join(" | ", TimetableWorkbook.LabelLines(data)).Replace("   ", " | "), data.ExportedAt);
        Halls(pdf, data);
        Instructors(pdf, data);
        Programs(pdf, data);
        return pdf.ToBytes();
    }

    /// <summary>The reduced PDF for every role.</summary>
    public static byte[] ToBytes(PublishedTimetable t)
    {
        using var pdf = new PdfReport(t.Title, t.Exported, t.ExportedAt);
        pdf.NewPage(t.Title);
        if (t.Rows.Count == 0) pdf.Text(PublishedTimetable.NoSections);
        else pdf.Table(t.Title, Columns(PublishedTimetable.Columns, 270, 48, 110, 142, 76, 0),
            [(null, t.Rows.Select(r => new[] { r.Course, r.Section.ToString(), r.Days, r.Time, r.Hall, r.Instructor }).ToList())]);
        return pdf.ToBytes();
    }

    /// <summary>Widths in points; 0 takes what is left of the page.</summary>
    private static List<Column> Columns(string[] headers, params double[] widths) =>
        headers.Zip(widths, (h, w) => new Column(h, w == 0 ? ContentWidth - widths.Sum() : w)).ToList();

    private static void Halls(PdfReport pdf, ExportData data)
    {
        var slots = Enumerable.Range(1, data.Slots.Count).Select(s => TimetableWorkbook.Time(data, s, 1)).ToList();
        foreach (var pattern in data.Patterns)
        {
            var title = $"{data.TermName} - halls, {pattern}";
            pdf.NewPage(title, $"Halls, {pattern}");
            pdf.Grid(title, "Hall", slots, TimetableWorkbook.HallView(data, pattern)
                .SelectMany(h => h.Lanes.Select(lane => (h.Label, (IReadOnlyList<Box>)lane
                    .Select(e => new Box(e.Start, e.Length, e.Text, TimetableWorkbook.Teacher(e.Section))).ToList())))
                .ToList());
        }
    }

    private static void Instructors(PdfReport pdf, ExportData data)
    {
        var order = data.Patterns.Select((p, i) => (p, i)).ToDictionary(x => x.p, x => x.i);
        var title = $"{data.TermName} - instructors";
        pdf.NewPage(title, "Instructors");
        // Placeholders have no SCI instructor (HC-029); sections that miss one come last (FR-058).
        var groups = data.Rows.Where(r => !r.IsPlaceholder).GroupBy(r => r.Instructor)
            .OrderBy(g => g.Key is null).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => ((string?)(g.Key ?? TimetableWorkbook.Unassigned), (IReadOnlyList<string[]>)g
                .OrderBy(r => order.GetValueOrDefault(r.Pattern, int.MaxValue)).ThenBy(r => r.StartSlot).ThenBy(r => r.Label, StringComparer.Ordinal).ThenBy(r => r.Section)
                .Select(r => new[] { r.Label, r.Title, r.Section.ToString(), r.Pattern, TimetableWorkbook.Time(data, r), r.Hall ?? TimetableWorkbook.NoHall }).ToList()))
            .ToList();
        if (groups.Count == 0) pdf.Text(PublishedTimetable.NoSections);
        else pdf.Table(title, Columns(["Course", "Title", "Section", "Days", "Time", "Hall"], 110, 0, 48, 110, 142, 76), groups);
    }

    private static void Programs(PdfReport pdf, ExportData data)
    {
        var title = $"{data.TermName} - programs (program, plan and year)";
        pdf.NewPage(title, "Programs");
        var byId = data.Rows.ToDictionary(r => r.SectionId);
        var groups = data.Programs.Where(p => byId.ContainsKey(p.SectionId))
            .GroupBy(p => (p.Group, p.Program, p.Plan, p.YearLevel)).OrderBy(g => g.Key.Group, StringComparer.Ordinal)
            .Select(g => ((string?)$"{g.Key.Group}: {g.Key.Program}, year {g.Key.YearLevel}, {(int)g.Key.Plan} plan", (IReadOnlyList<string[]>)g
                .Select(p => byId[p.SectionId]).OrderBy(r => r.Label, StringComparer.Ordinal).ThenBy(r => r.Section)
                .Select(r => new[] { r.Label, r.Title, r.Section.ToString(), r.Pattern, TimetableWorkbook.Time(data, r), r.Hall ?? TimetableWorkbook.NoHall, TimetableWorkbook.Teacher(r) }).ToList()))
            .ToList();
        if (groups.Count == 0) pdf.Text(PublishedTimetable.NoSections);
        else pdf.Table(title, Columns(["Course", "Title", "Section", "Days", "Time", "Hall", "Instructor"], 82, 0, 48, 106, 136, 66, 140), groups);
    }
}
