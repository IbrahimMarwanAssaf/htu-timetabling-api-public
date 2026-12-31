using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver.Evaluation;

namespace Timetabling.Infrastructure.Export;

/// <summary>An exported file (Excel or PDF): its name and bytes.</summary>
public sealed record ExportedFile(string FileName, byte[] Content)
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string PdfContentType = "application/pdf";
}

/// <summary>The two file formats of the export (FR-047, D-83).</summary>
public enum ExportFormat { Excel, Pdf }

/// <summary>
/// Export of a timetable version (FR-047, RPT-013, D-30): the full workbook (<see cref="TimetableWorkbook"/>) and PDF
/// (<see cref="TimetablePdf"/>) for the administrator and the Dean, and the reduced file of the Published version for every
/// role (<see cref="PublishedTimetable"/>, D-57, D-83). Reads only the database; the workbook's evaluation comes from the
/// shared evaluator through <see cref="ProblemInstanceBuilder"/> (NFR-006). The caller checks who may export what.
/// </summary>
public sealed class TimetableExporter(TimetablingDbContext db)
{
    /// <summary>The workbook of a version, or null if the version does not exist.</summary>
    public async Task<ExportedFile?> ExportAsync(Guid versionId, DateTimeOffset exportedAt, CancellationToken ct = default)
    {
        var data = await LoadAsync(versionId, exportedAt, ct);
        return data is null ? null : new ExportedFile(TimetableWorkbook.FileName(data), TimetableWorkbook.ToBytes(data));
    }

    /// <summary>The PDF of a version with the hall, instructor and program views (D-83), or null if the version does not exist.</summary>
    public async Task<ExportedFile?> ExportPdfAsync(Guid versionId, DateTimeOffset exportedAt, CancellationToken ct = default)
    {
        var data = await LoadAsync(versionId, exportedAt, ct, evaluate: false);
        return data is null ? null : new ExportedFile(TimetablePdf.FileName(data), TimetablePdf.ToBytes(data));
    }

    /// <summary>
    /// The reduced file of the term's Published version (D-57, D-77, D-83), or null when nothing is published. With
    /// <paramref name="instructorId"/> only that instructor's sections. No evaluation is made for it.
    /// </summary>
    public async Task<ExportedFile?> ExportPublishedAsync(int termId, ExportFormat format, int? instructorId, DateTimeOffset exportedAt, CancellationToken ct = default)
    {
        var published = await db.TimetableVersions.Where(v => v.TermId == termId && v.Status == VersionStatus.Published)
            .Select(v => (Guid?)v.Id).SingleOrDefaultAsync(ct);   // at most one per term (D-51)
        if (published is not { } id || await LoadAsync(id, exportedAt, ct, evaluate: false) is not { } data) return null;
        var mine = instructorId is null ? null
            : (await db.Assignments.Where(a => a.VersionId == id && a.InstructorId == instructorId).Select(a => a.SectionId).ToListAsync(ct)).ToHashSet();
        var timetable = PublishedTimetable.From(data, mine);
        return format == ExportFormat.Excel
            ? new ExportedFile(timetable.FileName("xlsx"), PublishedWorkbook.ToBytes(timetable))
            : new ExportedFile(timetable.FileName("pdf"), TimetablePdf.ToBytes(timetable));
    }

    /// <summary><paramref name="evaluate"/> false leaves out the evaluation, which only the workbook shows.</summary>
    public async Task<ExportData?> LoadAsync(Guid versionId, DateTimeOffset exportedAt, CancellationToken ct = default, bool evaluate = true)
    {
        var version = await db.TimetableVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == versionId, ct);
        if (version is null) return null;
        var term = await db.Terms.AsNoTracking().SingleAsync(t => t.Id == version.TermId, ct);
        var summer = term.Kind == TermKind.Summer;

        var slots = await db.TimeSlots.AsNoTracking().OrderBy(s => s.Index).Select(s => new { s.Start, s.End }).ToListAsync(ct);
        var patterns = await db.DayPatterns.AsNoTracking().OrderBy(p => p.Id).ToListAsync(ct);
        var halls = await db.Halls.AsNoTracking().OrderBy(h => h.Id).ToListAsync(ct);
        var instructors = await db.Instructors.AsNoTracking().ToDictionaryAsync(i => i.Id, ct);
        var codes = (await db.CourseCodes.AsNoTracking().OrderBy(c => c.Code).ToListAsync(ct))
            .ToLookup(c => c.CourseGroupId, c => c.Code);

        var assignments = await db.Assignments.AsNoTracking().Where(a => a.VersionId == versionId)
            .Join(db.Offerings, a => a.Section!.OfferingId, o => o.Id, (a, o) => new
            {
                a.SectionId, a.Section!.Number, a.Section.Provenance, a.DayPatternId, a.StartSlot, a.SessionSlot, a.HallId, a.InstructorId,
                a.LockTime, a.LockHall, a.LockInstructor,
                o.CourseGroupId, o.CourseGroup!.Label, o.CourseGroup.Title, o.CourseGroup.MeetingSlots, o.CourseGroup.IsPlaceholder, o.CourseGroup.IsOnline,
            })
            .ToListAsync(ct);

        var patternCode = patterns.ToDictionary(p => p.Id, p => p.Code);
        var hallCode = halls.ToDictionary(h => h.Id, h => h.Code);
        var rows = assignments.Select(a => new ExportRow(
                a.SectionId, a.Label, a.Title, string.Join(", ", codes[a.CourseGroupId]), a.Number,
                patternCode[a.DayPatternId], a.StartSlot, a.MeetingSlots,                        // D-39 block length
                a.HallId is { } h ? hallCode[h] : null,
                a.InstructorId is { } i ? instructors[i].Name : null,
                a.InstructorId is { } j ? instructors[j].Rank : null,
                a.LockTime, a.LockHall, a.LockInstructor,
                a.Provenance switch   // DATA-003
                {
                    null => null,
                    { SourceCell: null } p => p.SourceFile,   // a placeholder file has no cells
                    var p => $"{p.SourceFile} {p.SourceSheet}!{p.SourceCell}",
                })
            {
                IsPlaceholder = a.IsPlaceholder,
                IsOnline = a.IsOnline,
                Session = a.SessionSlot is { } k ? Session(a.DayPatternId, k) : null,
            })
            .ToList();

        // HC-027: the blocks and the session of a Bootcamp belong to two blocks of sheet Main.
        ExportSession? Session(int patternId, int slot)
        {
            var camp = patterns.Single(p => p.Id == patternId);
            if (camp.SessionDay == TeachingDays.None) return null;
            DayPattern Pair(TeachingDays days) => patterns.First(p => p.SessionDay == TeachingDays.None
                && (summer ? p.ForSummer : p.ForFallSpring) && (p.Days & days) == days);
            static string Names(IEnumerable<TeachingDays> days) => string.Join("/", days.Select(d => d.ToString().ToUpperInvariant()));
            // Fall and Spring have a pair with exactly the block days. Summer has not: each day goes to a pattern that has it.
            var blocks = Enum.GetValues<TeachingDays>().Where(d => d != TeachingDays.None && camp.Days.HasFlag(d)).GroupBy(Pair)
                .Select(g => new ExportBlock(g.Key.Code, g.Key.Days == camp.Days ? null : Names(g))).ToList();
            return new ExportSession(Names([camp.SessionDay]), slot, blocks, Pair(camp.SessionDay).Code);
        }

        // Blocks: the term's day patterns (D-04, HC-012), plus any other pattern the version uses. The Bootcamp patterns are
        // not blocks of their own: their parts are in the blocks of their days (HC-027).
        var usedPatterns = assignments.Select(a => a.DayPatternId).ToHashSet();
        var blockPatterns = patterns.Where(p => p.SessionDay == TeachingDays.None && ((summer ? p.ForSummer : p.ForFallSpring) || usedPatterns.Contains(p.Id)))
            .Select(p => p.Code).ToList();
        // Rows: the active halls (D-18), plus any inactive hall the version uses.
        var usedHalls = assignments.Where(a => a.HallId is not null).Select(a => a.HallId!.Value).ToHashSet();
        var gridHalls = halls.Where(h => h.IsActive || usedHalls.Contains(h.Id)).Select(h => h.Code).ToList();

        // Program view: the term's clash groups (D-12, D-15, D-44) and their sections in this version.
        var sectionsByCourse = assignments.ToLookup(a => a.CourseGroupId, a => a.SectionId);
        var programs = (await db.ClashGroups.AsNoTracking().Include(c => c.Courses).ToListAsync(ct))
            .Where(c => ClashGroupSelection.IsActive(c, term))
            .SelectMany(c => c.Courses.SelectMany(g => sectionsByCourse[g.Id])
                .Select(s => new ExportProgramRow(c.Name, c.Program, c.Plan, c.YearLevel, s)))
            .ToList();

        return new ExportData(term.Name, version.Name, version.Origin, version.Status, version.CreatedAt, exportedAt,
            slots.Select(s => (s.Start, s.End)).ToList(), blockPatterns, gridHalls, rows, programs,
            !evaluate ? null : await EvaluateAsync(version.Id, term.Id, instructors.ToDictionary(i => i.Key, i => i.Value.Name), hallCode, ct));
    }

    /// <summary>The shared evaluator with the default template (FR-054, D-26), as the evaluation endpoint does.</summary>
    private async Task<ExportEvaluation?> EvaluateAsync(Guid versionId, int termId, Dictionary<int, string> instructorNames,
        Dictionary<int, string> hallNames, CancellationToken ct)
    {
        var template = await db.ConstraintTemplates.AsNoTracking().SingleOrDefaultAsync(t => t.IsDefault, ct);
        if (template is null) return null;

        var builder = new ProblemInstanceBuilder(db);
        var instance = await builder.BuildForVersionAsync(termId, template.Id, versionId, ct);
        var result = Evaluator.Default().Evaluate(instance, await builder.LoadVersionAsync(versionId, ct));

        // Every section of the term, so violations name sections that this version may not place.
        var sectionNames = await db.Sections.AsNoTracking()
            .Join(db.Offerings.Where(o => o.TermId == termId), s => s.OfferingId, o => o.Id,
                (s, o) => new { s.Id, o.CourseGroup!.Label, s.Number })
            .ToDictionaryAsync(x => x.Id, x => TimetableWorkbook.CellText(x.Label, x.Number), ct);

        return new ExportEvaluation(template.Name, result, sectionNames, instructorNames, hallNames);
    }
}
