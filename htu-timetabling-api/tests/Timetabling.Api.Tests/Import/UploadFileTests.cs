using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using Timetabling.Api.Imports;
using Timetabling.Infrastructure.Import.Upload;

namespace Timetabling.Api.Tests.Import;

/// <summary>Small workbooks with sample data, laid out like the university's files.</summary>
internal static class SampleFiles
{
    public static readonly string[] FormHeader = ["Timestamp", "Instructor Name", "Select at least five courses", "Preferred time slot", "Ok with Saturday's", "What is your priority?"];

    public static byte[] Bytes(Action<XLWorkbook> fill)
    {
        using var wb = new XLWorkbook();
        fill(wb);
        using var stream = new MemoryStream();
        wb.SaveAs(stream);
        return stream.ToArray();
    }

    /// <summary>Sheet Main with slots 08:30 and 10:00; each row is day, hall, cell, instructor (first slot), cell, instructor (second slot).</summary>
    public static byte[] Timetable(string[][] rows, (string Name, int Column)[]? ranks = null) => Bytes(wb =>
    {
        var main = wb.AddWorksheet("Main");
        string[] header = ["Days", "HALL", "08:30-10:00", "Instructor", "10:00-11:30", "Instructor2"];
        for (var c = 0; c < header.Length; c++) main.Cell(1, c + 1).Value = header[c];
        for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < rows[r].Length; c++) main.Cell(r + 2, c + 1).Value = rows[r][c];
        var data = wb.AddWorksheet("Data");
        data.Cell(1, 1).Value = "Instructors";
        foreach (var ((name, column), i) in (ranks ?? []).Select((x, i) => (x, i))) data.Cell(i + 2, column).Value = name;
    });

    public static byte[] Form(params string[][] rows) => Bytes(wb =>
    {
        var ws = wb.AddWorksheet("Form Responses 1");
        for (var c = 0; c < FormHeader.Length; c++) ws.Cell(1, c + 1).Value = FormHeader[c];
        for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < rows[r].Length; c++) ws.Cell(r + 2, c + 2).Value = rows[r][c];
    });

    /// <summary>The file with one more part, or with <paramref name="content"/> in place of an existing one.</summary>
    public static byte[] WithPart(byte[] file, string name, byte[] content, bool replace = false)
    {
        var stream = new MemoryStream();
        stream.Write(file);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            if (replace) zip.GetEntry(name)!.Delete();
            using var part = zip.CreateEntry(name).Open();
            part.Write(content);
        }
        return stream.ToArray();
    }

    public static string ReadPart(byte[] file, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(file));
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }
}

/// <summary>FR-061, D-83: an upload is judged by its content, not only by its name. No database needed.</summary>
public class ExcelFileCheckTests
{
    private static readonly byte[] Good = SampleFiles.Timetable([["SUN/WED", "S-207", "FoC 1", ""]]);

    private static string Refusal(string name, byte[] content) => Assert.Throws<ImportFileException>(() => ExcelFileCheck.Check(name, content)).Message;

    [Fact]
    public void The_universitys_workbooks_and_the_form_are_accepted()
    {
        foreach (var name in new[] { SourceData.Fall2026, SourceData.Fall2025, SourceData.Summer2026 })
            ExcelFileCheck.Check(name, File.ReadAllBytes(SourceData.Workbook(name)));
        var folder = Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!;
        ExcelFileCheck.Check("form.xlsx", File.ReadAllBytes(Path.Combine(folder, "Fall 2027 Inst (Responses).xlsx")));
        ExcelFileCheck.Check("Upper.XLSX", Good);
    }

    [Fact]
    public void Macros_are_refused_by_name_and_by_content()
    {
        Assert.Contains("macros", Refusal("timetable.xlsm", Good));
        Assert.Contains("macros", Refusal("renamed.xlsx", SampleFiles.WithPart(Good, "xl/vbaProject.bin", [1, 2, 3])));
        Assert.Contains("macros", Refusal("renamed.xlsx", SampleFiles.WithPart(Good, "xl/macrosheets/sheet1.xml", [1, 2, 3])));

        // A VBA project under a harmless name is still declared in the content types; also when those are written in UTF-16.
        var types = SampleFiles.ReadPart(Good, "[Content_Types].xml").Replace("</Types>", "<Override PartName=\"/xl/other.bin\" ContentType=\"application/vnd.ms-office.vbaProject\"/></Types>");
        foreach (var encoding in new Encoding[] { new UTF8Encoding(false), Encoding.Unicode })
            Assert.Contains("macros", Refusal("renamed.xlsx", SampleFiles.WithPart(Good, "[Content_Types].xml", [.. encoding.GetPreamble(), .. encoding.GetBytes(types)], replace: true)));
    }

    [Fact]
    public void Other_files_are_refused_with_a_clear_reason()
    {
        Assert.Contains(".xlsx", Refusal("answers.csv", Good));
        Assert.Contains(".xlsx", Refusal("noextension", Good));
        Assert.Contains("empty", Refusal("a.xlsx", []));
        Assert.Contains("password", Refusal("a.xlsx", [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]));
        Assert.Contains("not an Excel workbook", Refusal("a.xlsx", "Name,Course"u8.ToArray()));
        Assert.Contains("damaged", Refusal("a.xlsx", "PK\u0003\u0004 but nothing else"u8.ToArray()));
        Assert.Contains("damaged", Refusal("a.xlsx", Good[..(Good.Length / 2)]));
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true)) zip.CreateEntry("readme.txt");
        Assert.Contains("not an Excel workbook", Refusal("a.xlsx", stream.ToArray()));
    }

    [Fact]
    public void Too_large_files_and_zip_bombs_are_refused()
    {
        Assert.Contains("10 MB", Refusal("a.xlsx", new byte[ExcelFileCheck.MaxBytes + 1]));
        var bomb = SampleFiles.WithPart(Good, "xl/media/big.bin", new byte[51 * 1024 * 1024]);
        Assert.True(bomb.Length < 1024 * 1024);   // small as a file, large when unpacked
        Assert.Contains("unpacks", Refusal("a.xlsx", bomb));
    }

    [Theory]
    [InlineData(@"..\..\Windows\evil.xlsx", "evil.xlsx")]
    [InlineData("/etc/cron.d/evil.xlsx", "evil.xlsx")]
    [InlineData("two\r\nlines.xlsx", "twolines.xlsx")]
    [InlineData(null, "")]
    public void The_shown_name_has_no_folder(string? sent, string shown) => Assert.Equal(shown, ExcelFileCheck.DisplayName(sent));
}

/// <summary>FR-061, D-83: previewed files wait in a private folder and don't stay. No database needed.</summary>
public sealed class PreviewStoreTests : IDisposable
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Clock clock = new();
    private readonly string root = Path.Combine(Path.GetTempPath(), $"htu-preview-tests-{Guid.NewGuid():N}");

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }

    private static Task<StoredPreview> Add(PreviewStore store, string name = "../evil.xlsx", bool canImport = true) =>
        store.AddAsync(name, ImportKind.Timetable, 1, "admin", "f", canImport, [1, 2, 3]);

    [Fact]
    public async Task A_file_is_found_only_by_its_owner_until_it_expires()
    {
        using var store = new PreviewStore(clock, root);
        var preview = await Add(store);
        Assert.Equal(store.Folder, Path.GetDirectoryName(preview.Path));   // the uploaded name is no path
        Assert.DoesNotContain("evil", preview.Path);
        Assert.Equal([1, 2, 3], await PreviewStore.ReadAsync(store.Find(preview.Id, "admin")!, default));
        Assert.Null(store.Find(preview.Id, "someone else"));

        clock.Now += PreviewStore.Lifetime;
        Assert.Null(store.Find(preview.Id, "admin"));
        store.Sweep();
        Assert.False(File.Exists(preview.Path));
    }

    [Fact]
    public async Task A_changed_file_is_not_returned_and_a_refused_file_is_not_kept()
    {
        using var store = new PreviewStore(clock, root);
        var preview = await Add(store);
        await File.WriteAllBytesAsync(preview.Path, [9]);
        Assert.Null(await PreviewStore.ReadAsync(preview, default));
        store.Remove(preview.Id);
        Assert.Null(store.Find(preview.Id, "admin"));
        Assert.False(File.Exists((await Add(store, canImport: false)).Path));
    }

    [Fact]
    public async Task Only_ten_files_wait_at_once()
    {
        using var store = new PreviewStore(clock, root);
        for (var i = 0; i < 12; i++) { await Add(store); clock.Now += TimeSpan.FromSeconds(1); }
        Assert.Equal(10, Directory.GetFiles(store.Folder, "*.xlsx").Length);
    }

    [Fact]
    public async Task A_stopped_server_deletes_its_files_and_the_next_one_those_of_a_crashed_server()
    {
        var stopped = new PreviewStore(clock, root);
        var left = (await Add(stopped)).Path;
        stopped.Dispose();
        Assert.False(File.Exists(left));

        var crashed = Path.Combine(root, "crashed");
        Directory.CreateDirectory(crashed);
        await File.WriteAllTextAsync(Path.Combine(crashed, ".lock"), "");
        await File.WriteAllBytesAsync(Path.Combine(crashed, "old.xlsx"), [1]);
        using var running = new PreviewStore(clock, root);
        using var next = new PreviewStore(clock, root);
        clock.Now += TimeSpan.FromMinutes(2);
        next.Sweep();
        Assert.False(Directory.Exists(crashed));
        Assert.True(Directory.Exists(running.Folder));   // still in use by the other server
    }
}
