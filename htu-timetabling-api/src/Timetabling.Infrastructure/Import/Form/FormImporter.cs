using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import.Reference;
using Timetabling.Infrastructure.Import.Workbook;

namespace Timetabling.Infrastructure.Import.Form;

/// <summary>
/// Step 2c of the importer (FR-020, FR-048): the instructor Google Form responses (sheet <c>Form Responses 1</c>)
/// → soft preferences (SC-001…SC-004, D-25) and ticked eligibility (D-23) for one term.
/// The Google Form has no "unavailable" field, so no hard unavailability is imported (D-25, D-29).
/// Respondents not yet in the system are added with their rank (Data!F:K + §12.5); without a rank they are reported.
/// Running it again replaces the term's preferences and ticked courses. Answers carried over from an earlier term are
/// replaced only for the instructors who answered (D-55); taught-before and admin-allowed courses are not touched.
/// With <c>addOnly</c> (the upload screen, FR-061, D-83) an instructor who already answered for the term keeps that answer
/// and a difference is reported (D-52); a term that has versions is only compared.
/// Answers the instructor sent in the system are never replaced by the file (FR-048, D-52): they are kept and reported.
/// A ticked course the administrator removed is not added: it is reported and marked on its removal record (D-52, D-55).
/// </summary>
public sealed class FormImporter(TimetablingDbContext db, ImportReference reference)
{
    public const string Sheet = "Form Responses 1";

    // Columns of the Google Form export.
    private const int ColName = 2, ColCourses = 3, ColSlots = 4, ColSaturday = 5, ColPriority = 6;

    private static readonly Dictionary<string, int> SlotStarts = new()
    {
        ["08:30"] = 1, ["10:00"] = 2, ["11:30"] = 3, ["13:00"] = 4, ["14:30"] = 5, ["16:00"] = 6,   // D-03
    };

    /// <summary>Issue kind of an answer that an add-only import did not take over.</summary>
    public const string KeptKind = "Already answered (kept)";

    public async Task<ImportReport> ImportAsync(
        Term term, string path, IReadOnlyDictionary<string, Rank> ranks, CancellationToken ct = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var wb = new XLWorkbook(stream);
        return await ImportAsync(term, wb, Path.GetFileName(path), ranks, addOnly: false, ct);
    }

    public async Task<ImportReport> ImportAsync(
        Term term, IXLWorkbook wb, string file, IReadOnlyDictionary<string, Rank> ranks, bool addOnly, CancellationToken ct = default)
    {
        var report = new ImportReport();
        var rows = ReadRows(wb);

        var groups = CourseGroupLookup.ByLabel(await db.CourseGroups.Include(g => g.Codes).ToListAsync(ct), reference);
        var instructors = await db.Instructors.Include(i => i.Aliases).ToListAsync(ct);
        var byName = new Dictionary<string, Instructor>();
        foreach (var i in instructors)
        {
            byName[i.Name] = i;
            foreach (var a in i.Aliases) byName.TryAdd(a.Alias, i);
        }

        // The upload screen runs this inside its own transaction, which the preview rolls back.
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        if (term.Id == 0) { db.Terms.Add(term); await db.SaveChangesAsync(ct); }
        var submitted = (await db.InstructorPreferences.Where(p => p.TermId == term.Id && p.SubmittedAt != null)
            .Select(p => p.InstructorId).ToListAsync(ct)).ToHashSet();                          // D-52
        var answered = new Dictionary<int, InstructorPreference>();   // add-only: this term's own answers, which are kept (D-52)
        var compareOnly = false;
        if (addOnly)
        {
            answered = await db.InstructorPreferences.AsNoTracking().Where(p => p.TermId == term.Id && p.CarriedFromTermId == null)
                .ToDictionaryAsync(p => p.InstructorId, ct);
            // A new answer changes A3 and A4 of every existing version, so a term with versions is only compared (D-83).
            compareOnly = await db.TimetableVersions.AnyAsync(v => v.TermId == term.Id, ct);
        }
        else
        {
            await db.InstructorPreferences.Where(p => p.TermId == term.Id && p.CarriedFromTermId == null && p.SubmittedAt == null).ExecuteDeleteAsync(ct);
            await db.Eligibilities.Where(e => e.TermId == term.Id && e.Source == EligibilitySource.Ticked && e.CarriedFromTermId == null
                                              && !submitted.Contains(e.InstructorId))
                .ExecuteDeleteAsync(ct);
        }
        var termNames = await db.Terms.ToDictionaryAsync(t => t.Id, t => t.Name, ct);

        var now = DateTimeOffset.UtcNow;
        var seen = new HashSet<string>();
        foreach (var row in rows)
        {
            var source = $"{file} {Sheet}!B{row.Row}";
            var formName = row.Name.Trim().TrimStart('ٍ').Trim();   // stray Arabic diacritic (excel-import skill)
            if (!reference.FormNameToInstructor.TryGetValue(formName, out var name)
                && !reference.FormNameToInstructor.TryGetValue(row.Name.Trim(), out name)
                // Someone added on the screens: the stored name or alias decides, never a guess (FR-051).
                && !(addOnly && byName.TryGetValue(formName, out var known) && (name = known.Name) is not null))
            {
                report.Issue("Response not matched", $"'{formName}'", source);
                continue;
            }
            if (!seen.Add(name))
            {
                report.Issue("Duplicate response", $"'{formName}' ({name}); the first one is kept", source);
                continue;
            }

            if (!byName.TryGetValue(name, out var instructor) && addOnly && !byName.TryGetValue(formName, out instructor))
            {
                // Perhaps renamed on the screens (D-52): adding the old name would make one person two. The administrator decides.
                report.Issue("Instructor not in the current list", $"'{name}' answered the form", source);
                continue;
            }
            if (instructor is not null && answered.TryGetValue(instructor.Id, out var own))
            {
                report.Issue(KeptKind, $"{name}: {Describe(own, row)}", source);
                continue;
            }
            if (compareOnly) { report.Issue(WorkbookImporter.NotAddedKind, $"answers of {name}", source); continue; }
            if (instructor is null)
            {
                if (!ranks.TryGetValue(name, out var rank))
                {
                    report.Issue("Instructor without rank", $"'{name}' answered the form", source);
                    continue;
                }
                instructor = new Instructor { Name = name, Rank = rank };
                db.Instructors.Add(instructor);
                byName[name] = instructor;
                report.Count("Instructors added");
            }
            if (formName != instructor.Name && !byName.ContainsKey(formName))
            {
                instructor.Aliases.Add(new InstructorAlias { Alias = formName });   // FR-051 aliases
                byName[formName] = instructor;
            }

            if (submitted.Contains(instructor.Id))
            {
                report.Issue("Skipped: answered in the system", $"{name}: the answers sent in the system for {term.Name} are kept", source);
                continue;
            }

            // D-55: the new form replaces all of this instructor's carried-over answers, ticked courses included.
            var answers = await FormAnswers.ReplaceAsync(db, instructor, term.Id, ct);

            // Ticked courses → eligibility (D-23) and course preference (SC-004).
            var ticked = new HashSet<string>();
            foreach (var title in row.Courses.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (!reference.FormCourseTitles.TryGetValue(title, out var label)
                    && !(addOnly && groups.Values.Where(g => !g.IsPlaceholder && g.Title == title).Distinct().ToList() is [var only] && (label = only.Label) is not null))
                    report.Issue("Unknown course title", $"{name}: '{title}'", source);
                else if (label is null) { }                                             // not an SCI timetabled course
                else if (reference.FormSpecialTopics.TryGetValue(label, out var topics)) ticked.UnionWith(topics);
                else ticked.Add(label);
            }
            foreach (var label in ticked)
            {
                if (!groups.TryGetValue(label, out var g)) { report.Issue("Unknown label", $"{name}: '{label}'", source); continue; }
                if (answers.Tick(g.Id) is { } record)                                   // D-55: shown to the administrator, not added
                {
                    if (record.CarriedFromTermId is { } from)
                        report.Issue(RemovalRecords.TickedAgainKind,
                            $"{name}: ticked '{label}' for {term.Name}; not added, {RemovalRecords.Describe(record)} in {termNames[from]}", source);
                    else
                        report.Issue(RemovalRecords.SkippedKind,
                            $"{name}: ticked '{label}' in {term.Name} skipped: {RemovalRecords.Describe(record)}", source);
                    continue;
                }
                report.Count("Ticked courses");
            }

            // Preferred slots (SC-001), Saturday (SC-002), priority (SC-003).
            var slots = new SortedSet<int>();
            foreach (var s in row.Slots.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (s.Length >= 5 && SlotStarts.TryGetValue(s[..5], out var idx)) slots.Add(idx);
                else report.Issue("Unknown slot", $"{name}: '{s}'", source);
            }
            var preference = new InstructorPreference
            {
                Instructor = instructor, TermId = term.Id, PreferredSlots = [.. slots],
                OkWithSaturday = ParseYesNo(row.Saturday, name, source, report),
                Priority = ParsePriority(row.Priority, name, source, report),
                Provenance = new Provenance { SourceFile = file, SourceSheet = Sheet, SourceCell = $"B{row.Row}", ImportedAt = now },
            };
            db.InstructorPreferences.Add(preference);
            report.Count("Preferences");
        }

        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return report;
    }

    /// <summary>The kept answer against the file's (D-52), without interpreting unclear answers again.</summary>
    private static string Describe(InstructorPreference own, FormRow row)
    {
        var slots = row.Slots.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Length >= 5 ? SlotStarts.GetValueOrDefault(s[..5]) : 0).Where(i => i > 0).Distinct().Order().ToList();
        var differs = new List<string>();
        if (!slots.SequenceEqual(own.PreferredSlots.Order())) differs.Add("preferred slots");
        if (row.Saturday.Trim().ToLowerInvariant() is "yes" or "no" && (row.Saturday.Trim().ToLowerInvariant() == "yes") != own.OkWithSaturday) differs.Add("Saturday");
        if (Enum.TryParse<PreferencePriority>(row.Priority.Trim(), ignoreCase: true, out var p) && p != own.Priority) differs.Add("priority");
        return differs.Count == 0 ? "the same time answers are already stored" : $"the file has other answers for {string.Join(", ", differs)}";
    }

    private static bool ParseYesNo(string v, string name, string source, ImportReport report)
    {
        switch (v.Trim().ToLowerInvariant())
        {
            case "yes": return true;
            case "no": return false;
            default:
                report.Issue("Unclear answer", $"{name}: Saturday '{v}'; treated as OK with Saturday", source);
                return true;
        }
    }

    private static PreferencePriority ParsePriority(string v, string name, string source, ImportReport report)
    {
        if (Enum.TryParse<PreferencePriority>(v.Trim(), ignoreCase: true, out var p)) return p;
        report.Issue("Unclear answer", $"{name}: priority '{v}'; treated as Time", source);
        return PreferencePriority.Time;
    }

    private sealed record FormRow(int Row, string Name, string Courses, string Slots, string Saturday, string Priority);

    private static List<FormRow> ReadRows(IXLWorkbook wb)
    {
        var ws = wb.Worksheet(Sheet);
        var last = ws.LastRowUsed()?.RowNumber() ?? 1;
        var rows = new List<FormRow>();
        for (var r = 2; r <= last; r++)
        {
            string T(int c) => ExcelText.Of(ws.Cell(r, c));
            if (T(ColName).Trim().Length == 0) continue;
            rows.Add(new FormRow(r, T(ColName), T(ColCourses), T(ColSlots), T(ColSaturday), T(ColPriority)));
        }
        return rows;
    }
}
