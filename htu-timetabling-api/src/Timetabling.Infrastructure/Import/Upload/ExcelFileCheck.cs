using System.IO.Compression;
using System.Text;

namespace Timetabling.Infrastructure.Import.Upload;

/// <summary>An uploaded file that can't be imported; the message is shown to the administrator (NFR-011).</summary>
public sealed class ImportFileException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Checks an uploaded file by its content before anything reads it (FR-061, D-83): a real <c>.xlsx</c> of at most 10 MB, without
/// macros, that doesn't unpack to an unreasonable size. A renamed <c>.xlsm</c> is recognised by what is inside it.
/// </summary>
public static class ExcelFileCheck
{
    public const long MaxBytes = 10 * 1024 * 1024;
    /// <summary>The university's workbooks unpack to about 0.5 MB in about 50 parts, so these limits only stop zip bombs.</summary>
    private const long MaxUnpackedBytes = 50L * 1024 * 1024;
    private const int MaxParts = 2000;

    private const string NotExcel = "The file is not an Excel workbook (.xlsx).";
    private const string HasMacros = "The file contains macros and can't be uploaded. In Excel choose 'Save as' and the type 'Excel Workbook (.xlsx)'.";
    private const string Damaged = "The file is damaged and can't be read.";

    /// <summary>The file name without folders and control characters, for display and as the source of the records; it is never used as a path.</summary>
    public static string DisplayName(string? fileName)
    {
        var name = new string((fileName ?? "").Split('/', '\\')[^1].Where(c => !char.IsControl(c)).ToArray()).Trim();
        return name.Length <= 150 ? name : name[..100] + "…" + name[^40..];
    }

    public static void Check(string displayName, byte[] content)
    {
        var dot = displayName.LastIndexOf('.');
        var extension = dot < 0 ? "" : displayName[dot..].ToLowerInvariant();
        if (extension == ".xlsm") throw new ImportFileException(HasMacros);
        if (extension != ".xlsx") throw new ImportFileException("Only Excel workbooks of the type .xlsx can be uploaded.");
        if (content.Length == 0) throw new ImportFileException("The file is empty.");
        if (content.LongLength > MaxBytes) throw new ImportFileException("The file is larger than 10 MB.");
        if (content.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0]))   // OLE: an old .xls or an encrypted workbook
            throw new ImportFileException("The file is an old .xls workbook or is protected with a password. Save it as .xlsx without a password.");
        if (!content.AsSpan().StartsWith("PK"u8)) throw new ImportFileException(NotExcel);

        try
        {
            using var zip = new ZipArchive(new MemoryStream(content, writable: false), ZipArchiveMode.Read);
            CheckParts(zip);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or NotSupportedException)
        {
            throw new ImportFileException(Damaged, e);
        }
    }

    private static void CheckParts(ZipArchive zip)
    {
        if (zip.Entries.Count > MaxParts) throw new ImportFileException("The file has too many parts to be a timetable workbook.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        string? types = null;
        var buffer = new byte[81920];
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (!names.Add(name)) throw new ImportFileException(Damaged);
            // Counted while unpacking: the size written in the file can be wrong on purpose.
            using var part = entry.Open();
            using var kept = name.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase) ? new MemoryStream() : null;
            for (int n; (n = part.Read(buffer)) > 0;)
            {
                if ((total += n) > MaxUnpackedBytes) throw new ImportFileException("The file unpacks to more than 50 MB and is refused.");
                kept?.Write(buffer, 0, n);
            }
            if (kept is not null) types = DecodeXml(kept.ToArray());
        }

        if (types is null || !names.Contains("xl/workbook.xml")) throw new ImportFileException(NotExcel);
        // Macro parts by name, and by the types the file declares: the macro-enabled workbook, VBA projects, Excel 4 macro sheets, ActiveX.
        string[] marks = ["vbaProject", "vbaData", "macro", "activeX"];
        if (marks.Any(m => types.Contains(m, StringComparison.OrdinalIgnoreCase) || names.Any(n => n.Contains(m, StringComparison.OrdinalIgnoreCase))))
            throw new ImportFileException(HasMacros);
        if (!types.Contains("spreadsheetml.sheet.main+xml", StringComparison.OrdinalIgnoreCase)) throw new ImportFileException(NotExcel);
    }

    /// <summary>UTF-8 or UTF-16, by the byte order mark, so a macro type can't hide behind the encoding.</summary>
    private static string DecodeXml(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
