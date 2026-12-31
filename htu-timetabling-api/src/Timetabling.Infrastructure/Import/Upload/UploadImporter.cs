using System.Data;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import.Form;
using Timetabling.Infrastructure.Import.Reference;
using Timetabling.Infrastructure.Import.Workbook;
using Timetabling.Infrastructure.Solving;

namespace Timetabling.Infrastructure.Import.Upload;

/// <summary>What an uploaded file holds: the timetable workbook of a term, or the answers of the instructor form.</summary>
public enum ImportKind { Timetable = 1, FormResponses = 2 }

public enum IssueSeverity { Error = 1, Warning = 2, Info = 3 }

public sealed record UploadIssue(IssueSeverity Severity, string Message, string? Source);

/// <summary>How an upload ended.</summary>
public enum UploadOutcome
{
    /// <summary>Read (preview) or saved (confirmation).</summary>
    Done = 1,
    /// <summary>Nothing may be saved; the issues have the errors.</summary>
    Blocked = 2,
    /// <summary>An optimisation run is queued or running (FR-060).</summary>
    RunActive = 3,
    /// <summary>The data is not the data of the preview any more.</summary>
    DataChanged = 4,
    /// <summary>Someone else is saving the same data at this moment.</summary>
    Busy = 5,
    TermMissing = 6,
}

public sealed record UploadResult(UploadOutcome Outcome, string? DataFingerprint = null,
    IReadOnlyDictionary<string, int>? Summary = null, IReadOnlyList<UploadIssue>? Issues = null);

/// <summary>
/// The Excel upload of the administrator (FR-020, FR-061, D-31, D-83). Preview and confirmation are the same import, with the
/// same importers as the import command, in one transaction; the preview rolls it back, so the two can't differ.
/// <list type="bullet">
/// <item>It only adds what is missing and lists the differences (D-52).</item>
/// <item>A term that already has timetable versions is only compared: a new section or a new answer would change the A1–A6
/// figures of those versions (HC-008, SC-001, SC-002), and nothing may do that by itself (D-83).</item>
/// <item>It is refused while a run is queued or running, and no run can start in the middle of it.</item>
/// </list>
/// Only the sheets named here are read, so student records in a file are never touched.
/// </summary>
public sealed class UploadImporter(TimetablingDbContext db)
{
    // The university's sheets have at most 75 (Main), 888 (Data) and 37 (form) rows and 220 columns.
    private const int MaxRows = 2000, MaxColumns = 500;

    /// <summary>Kinds that only inform; every other kind of the import report needs the administrator's attention.</summary>
    private static readonly HashSet<string> InfoKinds =
    [
        WorkbookImporter.AddedKind, WorkbookImporter.NotAddedKind, FormImporter.KeptKind, ReferenceImporter.DifferenceKind,
        RemovalRecords.SkippedKind, "Same section in two cells", "Rank to check", "Course name in a rank list",
    ];

    /// <param name="expectedFingerprint">Null for a preview. For a confirmation the fingerprint of its preview: with other data nothing is saved.</param>
    /// <exception cref="ImportFileException">The file is not a workbook of this kind.</exception>
    public async Task<UploadResult> RunAsync(int termId, ImportKind kind, string displayName, byte[] content, string? expectedFingerprint, CancellationToken ct)
    {
        using var wb = Open(content);
        CheckLayout(wb, kind);
        try
        {
            // The locks come before the first read, so everything below sees one state of the data. Others can still read.
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '5s'", ct);
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE runs, timetable_versions, offerings, instructor_preferences IN SHARE ROW EXCLUSIVE MODE", ct);

            if (await db.Terms.SingleOrDefaultAsync(t => t.Id == termId, ct) is not { } term) return new(UploadOutcome.TermMissing);
            if (await db.Runs.AnyAsync(r => r.Status == RunStatus.Queued || r.Status == RunStatus.Running, ct)) return new(UploadOutcome.RunActive);
            var fingerprint = await FingerprintAsync(termId, ct);
            if (expectedFingerprint is not null && expectedFingerprint != fingerprint) return new(UploadOutcome.DataChanged);

            var (report, errors) = await ImportAsync(term, kind, wb, displayName, ct);
            var ok = errors.Count == 0;
            var issues = errors.Select(e => new UploadIssue(IssueSeverity.Error, e, null))
                .Concat(report.Issues.Select(i => new UploadIssue(InfoKinds.Contains(i.Kind) ? IssueSeverity.Info : IssueSeverity.Warning, $"{i.Kind}: {i.Item}", i.Source))
                    .OrderBy(i => i.Severity))
                .ToList();
            if (ok && expectedFingerprint is not null) await tx.CommitAsync(ct);   // everything else is rolled back
            return new(ok ? UploadOutcome.Done : UploadOutcome.Blocked, fingerprint, ok ? report.Counts : new Dictionary<string, int>(), issues);
        }
        catch (Exception e) when (IsConflict(e))
        {
            return new(UploadOutcome.Busy);
        }
    }

    private async Task<(ImportReport Report, List<string> Errors)> ImportAsync(Term term, ImportKind kind, IXLWorkbook wb, string file, CancellationToken ct)
    {
        if (!await db.CourseGroups.AnyAsync(g => !g.IsPlaceholder, ct))
            return (new ImportReport(), ["The system has no courses yet. Run the import command first (FR-020)."]);
        var versions = await db.TimetableVersions.CountAsync(v => v.TermId == term.Id, ct);
        var reference = ImportReference.Load();
        var errors = new List<string>();
        if (versions > 0)
            errors.Add($"{term.Name} already has {versions} timetable version{(versions == 1 ? "" : "s")}. New data would change their figures (A1 to A6), so nothing is imported (D-83). " +
                       "The differences are listed; make the changes you need on the screens, or upload into a term without versions.");

        ImportReport report;
        if (kind == ImportKind.Timetable)
        {
            // An earlier term is history: its instructors are only matched, so nobody who has left is added again (D-23).
            var later = await db.Terms.AnyAsync(t => t.AcademicYearStart > term.AcademicYearStart
                                                     || (t.AcademicYearStart == term.AcademicYearStart && t.Kind > term.Kind), ct);
            var answered = await db.InstructorPreferences.AnyAsync(p => p.TermId == term.Id && p.CarriedFromTermId == null, ct);
            report = await new WorkbookImporter(db, reference).ImportAsync(term, wb, file, later ? WorkbookRole.History : WorkbookRole.CurrentTerm, addOnly: true, ct);
            if (versions == 0 && report.Counts.GetValueOrDefault("Assignments") == 0)
                errors.Add("The file has no timetable cell with a course and day pattern that the system knows.");
            else if (versions == 0 && !answered)
                report.Issue("Form responses first",
                    $"{term.Name} has no form responses of its own yet. After this import it has a timetable version, and form responses can't be uploaded any more (D-83)");
        }
        else
        {
            // No rank list belongs to this file, so it adds answers and never people (D-21).
            report = await new FormImporter(db, reference).ImportAsync(term, wb, file, new Dictionary<string, Rank>(), addOnly: true, ct);
            if (versions == 0 && report.Counts.GetValueOrDefault("Preferences") == 0) errors.Add("The file has no new answer of an instructor that the system knows.");
        }
        return (report, errors);
    }

    /// <summary>Everything an import reads or compares, so a change since the preview is noticed (contract part C: 409).</summary>
    private async Task<string> FingerprintAsync(int termId, CancellationToken ct) => RunInputs.Fingerprint(new
    {
        terms = await db.Terms.AsNoTracking().ToListAsync(ct),
        versions = await db.TimetableVersions.Where(v => v.TermId == termId).Select(v => v.Id).ToListAsync(ct),
        sections = await db.Offerings.Where(o => o.TermId == termId).Select(o => new { o.Id, o.CourseGroupId }).ToListAsync(ct),
        numbers = await db.Offerings.Where(o => o.TermId == termId).SelectMany(o => o.Sections).Select(s => new { s.OfferingId, s.Id, s.Number }).ToListAsync(ct),
        answers = await db.InstructorPreferences.Where(p => p.TermId == termId)
            .Select(p => new { p.InstructorId, p.CarriedFromTermId, p.PreferredSlots, p.OkWithSaturday, p.Priority }).ToListAsync(ct),
        eligible = await db.Eligibilities.Where(e => e.TermId == termId).Select(e => new { e.InstructorId, e.CourseGroupId, e.Source, e.CarriedFromTermId }).ToListAsync(ct),
        removed = await db.RemovedImportItems.Where(r => r.TermId == termId).Select(r => new { r.Kind, r.InstructorId, r.CourseGroupId }).ToListAsync(ct),
        instructors = await db.Instructors.Select(i => new { i.Id, i.Name, i.Rank }).ToListAsync(ct),
        names = await db.InstructorAliases.Select(a => new { a.InstructorId, a.Alias }).ToListAsync(ct),
        halls = await db.Halls.Select(h => new { h.Id, h.Code, h.IsActive }).ToListAsync(ct),
        hallNames = await db.Halls.SelectMany(h => h.Aliases).Select(a => new { a.HallId, a.Alias }).ToListAsync(ct),
        courses = await db.CourseGroups.Select(g => new { g.Id, g.Label, g.Title, g.MeetingSlots, g.IsPlaceholder }).ToListAsync(ct),
        patterns = await db.DayPatterns.Select(p => new { p.Id, p.Code, p.ForFallSpring, p.ForSummer }).ToListAsync(ct),
    });

    private static XLWorkbook Open(byte[] content)
    {
        try
        {
            return new XLWorkbook(new MemoryStream(content, writable: false));   // cached values only, nothing is recalculated
        }
        catch (Exception e) when (e is not OutOfMemoryException)   // ClosedXML has no exception type of its own for a bad file
        {
            throw new ImportFileException("The file can't be read as an Excel workbook. Open it in Excel, save it again as .xlsx and upload that copy.", e);
        }
    }

    private static void CheckLayout(IXLWorkbook wb, ImportKind kind)
    {
        IXLWorksheet Sheet(string name)
        {
            if (!wb.TryGetWorksheet(name, out var ws)) throw new ImportFileException($"The file has no sheet '{name}', so it is not {What(kind)}.");
            CheckSize(ws);
            return ws;
        }

        if (kind == ImportKind.Timetable)
        {
            var main = Sheet("Main");
            if (wb.TryGetWorksheet("Data", out var data)) CheckSize(data);
            if (Text(main, 1) != "Days" || Text(main, 2) != "HALL" || !Enumerable.Range(3, MaxColumns).Any(c => Text(main, c).StartsWith("08:30", StringComparison.Ordinal)))
                throw new ImportFileException("Row 1 of sheet 'Main' must have 'Days', 'HALL' and the time slots from '08:30-10:00', as in the university's timetable workbook.");
            return;
        }
        var form = Sheet(FormImporter.Sheet);
        string[] expected = ["name", "courses", "time slot", "saturday", "priority"];   // the questions in columns B to F
        for (var i = 0; i < expected.Length; i++)
            if (!Text(form, i + 2).Contains(expected[i], StringComparison.OrdinalIgnoreCase))
                throw new ImportFileException($"Column {(char)('B' + i)} of sheet '{FormImporter.Sheet}' must be the question about '{expected[i]}'. The columns B to F are: name, courses, time slots, Saturday, priority.");
    }

    private static string What(ImportKind kind) => kind == ImportKind.Timetable ? "a timetable workbook of the university" : "an export of the instructor form";

    private static string Text(IXLWorksheet ws, int column) => ExcelText.Of(ws.Cell(1, column)).Trim();

    private static void CheckSize(IXLWorksheet ws)
    {
        if (ws.RangeUsed() is { } used && (used.LastRow().RowNumber() > MaxRows || used.LastColumn().ColumnNumber() > MaxColumns))
            throw new ImportFileException($"Sheet '{ws.Name}' has more than {MaxRows} rows or {MaxColumns} columns, so it is not a file of the university. Delete the content outside the table.");
    }

    /// <summary>Two people saved at the same time: serialisation failure, deadlock, lock timeout or a unique index.</summary>
    private static bool IsConflict(Exception e)
    {
        for (Exception? x = e; x is not null; x = x.InnerException)
            if (x is PostgresException
                {
                    SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected
                        or PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.UniqueViolation
                }) return true;
        return false;
    }
}
