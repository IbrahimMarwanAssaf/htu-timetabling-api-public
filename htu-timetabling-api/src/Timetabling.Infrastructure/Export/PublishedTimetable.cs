using Timetabling.Domain;
using ClosedXML.Excel;

namespace Timetabling.Infrastructure.Export;

/// <summary>
/// One row of the reduced download (FR-047, D-57, D-83): course, section, days, time, hall and instructor. It has no other
/// field on purpose, so the files made from it cannot show a load, rank, preference, penalty or lock.
/// </summary>
public sealed record PublishedRow(string Course, int Section, string Days, string Time, string Hall, string Instructor);

/// <summary>
/// The Published timetable of a term as every role may download it (FR-047, RPT-013, D-57, D-83). Version name and run data
/// are left out (D-77). <c>Mine</c>: only the signed-in instructor's sections, in the order of the week.
/// </summary>
public sealed record PublishedTimetable(string TermName, bool Mine, DateTimeOffset ExportedAt, IReadOnlyList<PublishedRow> Rows)
{
    public static readonly string[] Columns = ["Course", "Section", "Days", "Time", "Hall", "Instructor"];
    public const string Online = "Online";
    public const string NoSections = "No sections in this timetable.";

    public string Title => $"{TermName} timetable{(Mine ? " - my sections" : "")}";
    public string Exported => $"Exported: {JordanTime.Labelled(ExportedAt)}";
    public string FileName(string extension) =>
        $"{TimetableWorkbook.SafeFileName($"{TermName} {(Mine ? "my timetable" : "timetable")} {JordanTime.Text(ExportedAt, "yyyy-MM-dd HHmm")}")}.{extension}";

    /// <summary>The reduced rows of a version; with <paramref name="mine"/> only the sections with these IDs.</summary>
    public static PublishedTimetable From(ExportData data, IReadOnlySet<int>? mine = null)
    {
        var order = data.Patterns.Select((p, i) => (p, i)).ToDictionary(x => x.p, x => x.i);
        var rows = data.Rows.Where(r => mine is null || mine.Contains(r.SectionId));
        rows = mine is null
            ? rows.OrderBy(r => r.Label, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Section)
            : rows.OrderBy(r => order.GetValueOrDefault(r.Pattern, int.MaxValue)).ThenBy(r => r.StartSlot).ThenBy(r => r.Label, StringComparer.Ordinal).ThenBy(r => r.Section);
        return new PublishedTimetable(data.TermName, mine is not null, data.ExportedAt, rows.Select(r => new PublishedRow(
            r.Title.Length == 0 || r.Title == r.Label ? r.Label : $"{r.Label} - {r.Title}",
            r.Section, r.Pattern, TimetableWorkbook.Time(data, r), HallText(r), TimetableWorkbook.Teacher(r))).ToList());
    }

    /// <summary>Without a hall: online (HC-028), held by another school outside SCI's halls (HC-029), or simply none.</summary>
    private static string HallText(ExportRow r) =>
        r.Hall ?? (r.IsOnline ? Online : r.IsPlaceholder ? TimetableWorkbook.OtherSchool : TimetableWorkbook.NoHall);
}

/// <summary>Writes the reduced download as an Excel workbook with the one sheet <c>Timetable</c> (FR-047, D-57, D-83).</summary>
public static class PublishedWorkbook
{
    private const int HeaderRow = 4;

    public static byte[] ToBytes(PublishedTimetable t)
    {
        using var wb = new XLWorkbook();
        wb.Properties.Title = t.Title;
        wb.Properties.Created = t.ExportedAt.UtcDateTime;
        var ws = wb.AddWorksheet("Timetable");
        ws.Cell(1, 1).Value = t.Title;
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 13;
        ws.Cell(2, 1).Value = t.Exported;

        for (var c = 0; c < PublishedTimetable.Columns.Length; c++) ws.Cell(HeaderRow, c + 1).Value = PublishedTimetable.Columns[c];
        var header = ws.Range(HeaderRow, 1, HeaderRow, PublishedTimetable.Columns.Length);
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#D9D9D9");

        var row = HeaderRow + 1;
        foreach (var r in t.Rows)
        {
            XLCellValue[] values = [r.Course, r.Section, r.Days, r.Time, r.Hall, r.Instructor];
            for (var c = 0; c < values.Length; c++) ws.Cell(row, c + 1).Value = values[c];
            row++;
        }
        if (t.Rows.Count == 0) ws.Cell(row, 1).Value = PublishedTimetable.NoSections;
        else ws.Range(HeaderRow, 1, row - 1, PublishedTimetable.Columns.Length).SetAutoFilter();

        int[] widths = [52, 9, 20, 26, 15, 28];
        for (var c = 0; c < widths.Length; c++) ws.Column(c + 1).Width = widths[c];
        ws.SheetView.FreezeRows(HeaderRow);
        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.PaperSize = XLPaperSize.A4Paper;
        ws.PageSetup.FitToPages(1, 0);
        ws.PageSetup.SetRowsToRepeatAtTop(HeaderRow, HeaderRow);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }
}
