using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import.Reference;

namespace Timetabling.Infrastructure.Import.Workbook;

/// <summary>How a workbook is used.</summary>
public enum WorkbookRole
{
    /// <summary>The term being planned: instructors are created with their ranks (Data!F:K + §12.5).</summary>
    CurrentTerm = 1,
    /// <summary>An earlier term, read for "taught before" (D-23): instructors are only matched, never created.</summary>
    History = 2,
}

/// <summary>
/// Step 2b of the importer (FR-020): one HTU workbook → instructors, the term's offering and sections, and its
/// timetable as a <see cref="TimetableVersion"/> (Origin = Import). Every section keeps its source cell (DATA-003).
/// Run the reference import first. Running it again for the same term replaces the imported data of that term.
/// With <c>addOnly</c> (the upload screen, FR-061, D-83) it replaces nothing: missing courses, sections and instructors are
/// added, existing ones are kept and every difference is reported (D-52); a term that has versions is only compared.
/// </summary>
public sealed class WorkbookImporter(TimetablingDbContext db, ImportReference reference)
{
    /// <summary>Summer workbook pattern codes → seeded pattern codes (DEVELOPMENT_LOG, step 2e).</summary>
    private static readonly Dictionary<string, string> PatternAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SUN/MON/TUS/WED"] = "SUN/MON/TUE/WED",
        ["THR/SAT"] = "THU/SAT",
    };

    /// <summary>Issue kinds of an add-only import (FR-061).</summary>
    public const string AddedKind = "Added", NotAddedKind = "In the file only (not added)", UnassignedKind = "Placeholder instead of an instructor";

    public async Task<ImportReport> ImportAsync(Term term, string path, WorkbookRole role, CancellationToken ct = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var wb = new XLWorkbook(stream);
        return await ImportAsync(term, wb, Path.GetFileName(path), role, addOnly: false, ct);
    }

    public async Task<ImportReport> ImportAsync(Term term, IXLWorkbook wb, string file, WorkbookRole role, bool addOnly, CancellationToken ct = default)
    {
        var report = new ImportReport();
        var cells = MainSheet.Read(wb.Worksheet("Main"), reference, report);
        Dictionary<string, Rank> ranks = [];
        if (role == WorkbookRole.CurrentTerm)
        {
            if (!addOnly || wb.Worksheets.Contains("Data")) ranks = RankSheet.Read(wb.Worksheet("Data"), reference, report);
            else report.Issue("Sheet 'Data' missing", "ranks were not read, so instructors who are not in the system are not added", file);
        }

        // Placeholders of other schools come from their own file (HC-029, FR-056); the workbook's sections are SCI's.
        var groups = CourseGroupLookup.ByLabel(await db.CourseGroups.Include(g => g.Codes).Where(g => !g.IsPlaceholder).ToListAsync(ct), reference);
        if (groups.Count == 0) throw new InvalidOperationException("Run the reference import first: there are no course groups.");

        foreach (var c in cells.Where(c => !groups.ContainsKey(c.Label)))
            report.Issue("Unknown label", $"'{c.Raw}'", $"{file} Main!{c.Address}");
        cells = cells.Where(c => groups.ContainsKey(c.Label)).Select(c => c with { Label = groups[c.Label].Label }).ToList();
        cells = MainSheet.ApplyDuplicateRule(cells, l => groups[l].MeetingSlots, report);

        // The upload screen runs this inside its own transaction, which the preview rolls back.
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        if (term.Id == 0) { db.Terms.Add(term); await db.SaveChangesAsync(ct); }
        // D-52, D-83: a section the administrator deactivated stays inactive when the term is imported again.
        var inactive = (await db.Offerings.Where(o => o.TermId == term.Id).SelectMany(o => o.Sections.Where(s => !s.IsActive), (o, s) => new { o.CourseGroupId, s.Number })
            .ToListAsync(ct)).Select(x => (x.CourseGroupId, x.Number)).ToHashSet();
        var existing = new Dictionary<int, Offering>();   // by course group; only an add-only import keeps any
        if (addOnly)
        {
            existing = await db.Offerings.Include(o => o.Sections).Where(o => o.TermId == term.Id).ToDictionaryAsync(o => o.CourseGroupId, ct);
            await ReportUploadDifferencesAsync(term, cells, ranks, groups, existing, file, report, ct);
            // New sections would be unscheduled in every existing version and change its A1 (HC-008), so nothing is added (D-83).
            if (await db.TimetableVersions.AnyAsync(v => v.TermId == term.Id, ct)) return report;
        }
        else await RemovePreviousImportAsync(term, ct);

        var instructors = await ResolveInstructorsAsync(cells, ranks, role, file, addOnly, report, ct);
        var patterns = await db.DayPatterns.Where(p => p.SessionDay == TeachingDays.None).ToDictionaryAsync(p => p.Code, StringComparer.OrdinalIgnoreCase, ct);
        var halls = await HallLookupAsync(ct);
        var now = DateTimeOffset.UtcNow;

        var version = new TimetableVersion
        {
            Id = Guid.NewGuid(), TermId = term.Id, Name = $"Imported from {file}", Origin = VersionOrigin.Import,
            Status = VersionStatus.Draft, CreatedAt = now,
        };
        db.TimetableVersions.Add(version);

        foreach (var byGroup in cells.GroupBy(c => c.Label))
        {
            if (!existing.TryGetValue(groups[byGroup.Key].Id, out var offering))
            {
                offering = new Offering { TermId = term.Id, CourseGroupId = groups[byGroup.Key].Id };
                db.Offerings.Add(offering);
            }
            foreach (var c in byGroup.OrderBy(c => c.Section))
            {
                var section = offering.Sections.FirstOrDefault(s => s.Number == c.Section);   // D-52: an existing section stays as it is
                if (section is null)
                {
                    section = new Section
                    {
                        Number = c.Section, IsActive = !inactive.Contains((offering.CourseGroupId, c.Section)),
                        Provenance = new Provenance { SourceFile = file, SourceSheet = "Main", SourceCell = c.Address, ImportedAt = now },
                    };
                    offering.Sections.Add(section);
                    if (addOnly) report.Count("Sections added");
                }
                if (!section.IsActive)
                {
                    report.Issue("Section kept inactive", $"{c.Label} {c.Section}: deactivated by the administrator (D-52)", $"{file} Main!{c.Address}");
                    if (addOnly) continue;   // D-83: an upload makes a new version, which leaves inactive sections out
                }

                var patternCode = NormalisePattern(c.Pattern);
                if (!patterns.TryGetValue(patternCode, out var pattern))
                {
                    report.Issue("Unknown day pattern", $"'{c.Pattern}' for {c.Raw}", $"{file} Main!A{c.Row}");
                    continue;
                }
                int? hallId = halls.TryGetValue(c.Hall, out var h) ? h : null;
                if (hallId is null)
                    report.Issue(c.Hall == "Please Select" ? "No hall" : "Hall not in the SCI list (D-18)",
                        $"'{c.Hall}' for {c.Raw}", $"{file} Main!B{c.Row}");

                int? instructorId = c.Instructor is not null && instructors.TryGetValue(c.Instructor, out var i) ? i.Id : null;
                version.Assignments.Add(new Assignment
                {
                    Section = section, DayPatternId = pattern.Id, StartSlot = c.Slot, HallId = hallId, InstructorId = instructorId,
                });
                report.Count("Assignments");
                if (instructorId is null) report.Count("Assignments without instructor");
            }
            report.Count("Sections", byGroup.Count());
        }
        report.Count("Course groups offered", cells.Select(c => c.Label).Distinct().Count());

        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return report;
    }

    /// <summary>
    /// What an add-only import adds, and what it keeps although the file says something else (D-52, FR-020, FR-023). For a
    /// term with versions it lists what the file has and the term doesn't.
    /// </summary>
    private async Task ReportUploadDifferencesAsync(Term term, List<MainCell> cells, Dictionary<string, Rank> ranks,
        Dictionary<string, CourseGroup> groups, Dictionary<int, Offering> existing, string file, ImportReport report, CancellationToken ct)
    {
        var addedKind = await db.TimetableVersions.AnyAsync(v => v.TermId == term.Id, ct) ? NotAddedKind : AddedKind;
        foreach (var byGroup in cells.GroupBy(c => c.Label).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var offering = existing.GetValueOrDefault(groups[byGroup.Key].Id);
            var stored = offering?.Sections.Select(s => s.Number).ToHashSet() ?? [];
            var inFile = byGroup.Select(c => c.Section).ToHashSet();
            if (inFile.Except(stored).Order().ToList() is { Count: > 0 } missing)
                report.Issue(addedKind, $"{(offering is null ? "course " : "")}'{byGroup.Key}': section{(missing.Count == 1 ? "" : "s")} {string.Join(", ", missing)}",
                    $"{file} Main!{byGroup.First(c => c.Section == missing[0]).Address}");
            if (stored.Except(inFile).Order().ToList() is { Count: > 0 } kept)
                report.Issue(ReferenceImporter.DifferenceKind, $"'{byGroup.Key}': section{(kept.Count == 1 ? "" : "s")} {string.Join(", ", kept)} of the term {(kept.Count == 1 ? "is" : "are")} not in the file", file);
        }
        var labels = groups.Values.Distinct().ToDictionary(g => g.Id, g => g.Label);
        var fileLabels = cells.Select(c => c.Label).ToHashSet();
        foreach (var label in existing.Keys.Where(labels.ContainsKey).Select(id => labels[id]).Where(l => !fileLabels.Contains(l)).Order(StringComparer.Ordinal))
            report.Issue(ReferenceImporter.DifferenceKind, $"course '{label}' of the term is not in the file", file);

        // FR-023: X1…X4 stand for a person who is not known yet (FR-058); CanonicalInstructor makes them unassigned.
        foreach (var c in cells.Where(c => c.Instructor is null && c.InstructorRaw is not null && c.InstructorRaw != "Please Select"))
            report.Issue(UnassignedKind, $"'{c.InstructorRaw}' for {c.Label} {c.Section}; the section has no instructor", $"{file} Main!{c.Address}");

        // D-04, HC-012: Summer has its own day patterns.
        var usable = await db.DayPatterns.Where(p => term.Kind == TermKind.Summer ? p.ForSummer : p.ForFallSpring).Select(p => p.Code).ToListAsync(ct);
        var known = await db.DayPatterns.Select(p => p.Code).ToListAsync(ct);
        foreach (var p in cells.Select(c => NormalisePattern(c.Pattern)).Distinct()
                     .Where(p => known.Contains(p, StringComparer.OrdinalIgnoreCase) && !usable.Contains(p, StringComparer.OrdinalIgnoreCase)))
            report.Issue("Day pattern not used in this term", $"'{p}' is not a {term.Kind} pattern (HC-012); is this the file of {term.Name}?", file);

        // D-21, FR-051: a rank set on the screen is kept. Column G is one list for two ranks (D-45), so that is no difference.
        static Rank Listed(Rank r) => r == Rank.AssociateProfessor ? Rank.AssistantProfessor : r;
        foreach (var i in (await db.Instructors.AsNoTracking().ToListAsync(ct)).OrderBy(i => i.Name, StringComparer.Ordinal))
            if (ranks.TryGetValue(i.Name, out var rank) && Listed(rank) != Listed(i.Rank))
                report.Issue(ReferenceImporter.DifferenceKind, $"{i.Name}: rank {i.Rank}, the file says {rank}", file);
    }

    /// <summary>
    /// Removes the term's offering and imported versions so the import can run again. Placeholders stay: they are the
    /// administrator's data, not from the workbook (FR-056, D-52).
    /// </summary>
    private async Task RemovePreviousImportAsync(Term term, CancellationToken ct)
    {
        if (await db.TimetableVersions.AnyAsync(v => v.TermId == term.Id && v.Origin != VersionOrigin.Import, ct))
            throw new InvalidOperationException(
                $"{term.Name} already has timetable versions that were not imported; re-importing would delete them.");
        await db.TimetableVersions.Where(v => v.TermId == term.Id).ExecuteDeleteAsync(ct);   // assignments cascade
        await db.Offerings.Where(o => o.TermId == term.Id && !o.CourseGroup!.IsPlaceholder).ExecuteDeleteAsync(ct);   // sections cascade
    }

    private async Task<Dictionary<string, Instructor>> ResolveInstructorsAsync(
        List<MainCell> cells, Dictionary<string, Rank> ranks, WorkbookRole role, string file, bool addOnly, ImportReport report,
        CancellationToken ct)
    {
        var all = await db.Instructors.Include(i => i.Aliases).ToListAsync(ct);
        var byName = new Dictionary<string, Instructor>();
        foreach (var i in all)
        {
            byName[i.Name] = i;
            foreach (var a in i.Aliases) byName.TryAdd(a.Alias, i);
        }

        foreach (var c in cells.Where(c => c.Instructor is not null))
        {
            var name = c.Instructor!;
            if (byName.ContainsKey(name)) continue;
            if (role == WorkbookRole.History)
            {
                report.Issue("Instructor not in the current list", $"'{name}'", $"{file} Main!{c.Address}");
                continue;
            }
            if (!ranks.TryGetValue(name, out var rank))
            {
                // Never guess a rank (D-21): the cell is imported unassigned and the administrator adds the person.
                report.Issue("Instructor without rank", $"'{name}'", $"{file} Main!{c.Address}");
                continue;
            }
            var instructor = new Instructor { Name = name, Rank = rank };
            foreach (var (alias, canonical) in reference.InstructorNameAliases)
                if (canonical == name && !byName.ContainsKey(alias)) instructor.Aliases.Add(new InstructorAlias { Alias = alias });
            db.Instructors.Add(instructor);
            byName[name] = instructor;
            foreach (var a in instructor.Aliases) byName[a.Alias] = instructor;
            report.Count("Instructors added");
            // Named, so the administrator notices someone who is stored under another name (D-52).
            if (addOnly) report.Issue(AddedKind, $"instructor '{name}' ({rank})", $"{file} Main!{c.Address}");
        }
        await db.SaveChangesAsync(ct);
        return byName;
    }

    private async Task<Dictionary<string, int>> HallLookupAsync(CancellationToken ct)
    {
        var halls = await db.Halls.Include(h => h.Aliases).Where(h => h.IsActive).ToListAsync(ct);
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in halls)
        {
            map[h.Code] = h.Id;
            foreach (var a in h.Aliases) map[a.Alias] = h.Id;
        }
        return map;
    }

    private static string NormalisePattern(string raw)
    {
        var code = string.Concat(raw.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
        return PatternAliases.GetValueOrDefault(code, code);
    }
}
