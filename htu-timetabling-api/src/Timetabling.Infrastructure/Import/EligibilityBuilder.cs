using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import.Reference;

namespace Timetabling.Infrastructure.Import;

/// <summary>
/// The two eligibility sources besides ticked courses (D-23, HC-009): "taught before" from earlier terms,
/// and courses allowed by the administrator (D-41). Both are stored per planned term and rebuilt on each run.
/// </summary>
public sealed class EligibilityBuilder(TimetablingDbContext db)
{
    /// <summary>
    /// Every instructor who taught a course group in an earlier term may teach it again (D-23). Only imported and
    /// Published timetables count (D-55). A course the administrator removed from the instructor in this term is
    /// skipped and reported (D-52). For Fall 2026/27 the earlier terms are Fall 2025/26 and Summer 2025/26.
    /// </summary>
    public async Task<ImportReport> RebuildTaughtBeforeAsync(Term term, CancellationToken ct = default)
    {
        var report = new ImportReport();
        var removed = await RemovalRecords.LoadAsync(db, ct);
        var wanted = new HashSet<(int InstructorId, int CourseGroupId)>();
        var skipped = new List<(int InstructorId, int CourseGroupId, RemovedImportItem Record)>();
        foreach (var pair in await TaughtBeforeAsync(term, ct))
        {
            if (removed.Eligible(pair.InstructorId, pair.CourseGroupId, term.Id) is { } r) skipped.Add((pair.InstructorId, pair.CourseGroupId, r));
            else wanted.Add(pair);
        }

        var existing = await db.Eligibilities.Where(e => e.TermId == term.Id && e.Source == EligibilitySource.TaughtBefore).ToListAsync(ct);
        db.Eligibilities.RemoveRange(existing.Where(e => !wanted.Contains((e.InstructorId, e.CourseGroupId))));
        db.Eligibilities.AddRange(wanted.Except(existing.Select(e => (e.InstructorId, e.CourseGroupId))).Select(p => new Eligibility
        {
            InstructorId = p.InstructorId, CourseGroupId = p.CourseGroupId, Source = EligibilitySource.TaughtBefore, TermId = term.Id,
        }));
        await db.SaveChangesAsync(ct);
        report.Count("Taught before", wanted.Count);

        if (skipped.Count > 0)
        {
            var names = await db.Instructors.ToDictionaryAsync(i => i.Id, i => i.Name, ct);
            var labels = await db.CourseGroups.ToDictionaryAsync(g => g.Id, g => g.Label, ct);
            foreach (var (i, g, r) in skipped)
                report.Issue(RemovalRecords.SkippedKind,
                    $"{names[i]}: taught before '{labels[g]}' in {term.Name} skipped: {RemovalRecords.Describe(r)}");
        }
        return report;
    }

    /// <summary>Instructor and course group pairs of the imported and Published timetables of all terms before this one (D-55).</summary>
    public async Task<List<(int InstructorId, int CourseGroupId)>> TaughtBeforeAsync(Term term, CancellationToken ct = default)
    {
        var earlier = EarlierTerms(term);
        var pairs = await db.Assignments
            .Where(a => a.InstructorId != null)
            .Where(a => db.TimetableVersions.Any(v => v.Id == a.VersionId && earlier.Any(t => t.Id == v.TermId)
                                                     && (v.Origin == VersionOrigin.Import || v.Status == VersionStatus.Published)))
            .Select(a => new { InstructorId = a.InstructorId!.Value, a.Section!.OfferingId })
            .Join(db.Offerings, x => x.OfferingId, o => o.Id, (x, o) => new { x.InstructorId, o.CourseGroupId })
            .Distinct()
            .ToListAsync(ct);
        return pairs.Select(p => (p.InstructorId, p.CourseGroupId)).ToList();
    }

    /// <summary>Terms before this one. Within an academic year: Fall, Spring, Summer (D-01, D-38), the order of <see cref="TermKind"/>.</summary>
    public IQueryable<Term> EarlierTerms(Term term) =>
        db.Terms.Where(t => t.AcademicYearStart < term.AcademicYearStart
                            || (t.AcademicYearStart == term.AcademicYearStart && t.Kind < term.Kind));

    /// <summary>
    /// Administrator-allowed courses from the reference file (D-41, D-48). Add-only (D-52): entries set on the screens
    /// are kept, and the ones not in the file are reported as differences.
    /// </summary>
    public async Task<ImportReport> ImportAllowedByAdminAsync(Term term, ImportReference reference, CancellationToken ct = default)
    {
        var report = new ImportReport();
        var groups = CourseGroupLookup.ByLabel(await db.CourseGroups.Include(g => g.Codes).ToListAsync(ct), reference);
        var instructors = await db.Instructors.ToDictionaryAsync(i => i.Name, ct);

        // D-52: never remove or replace what the administrator set on the screens; add only what is missing.
        var existing = (await db.Eligibilities.Where(e => e.TermId == term.Id && e.Source == EligibilitySource.AllowedByAdmin)
            .Select(e => new { e.InstructorId, e.CourseGroupId }).ToListAsync(ct))
            .Select(e => (e.InstructorId, e.CourseGroupId)).ToHashSet();
        var wanted = new HashSet<(int, int)>();
        var removed = await RemovalRecords.LoadAsync(db, ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var (name, labels) in reference.AllowedByAdmin)
        {
            if (!instructors.TryGetValue(name, out var instructor))
            {
                report.Issue("Instructor not in the current list", $"'{name}' (allowed courses)", ReferenceImporter.Source);
                continue;
            }
            foreach (var label in labels)
            {
                if (!groups.TryGetValue(label, out var g))
                {
                    report.Issue("Unknown label", $"{name}: allowed '{label}'", ReferenceImporter.Source);
                    continue;
                }
                wanted.Add((instructor.Id, g.Id));
                if (removed.Eligible(instructor.Id, g.Id, term.Id) is { } ra)
                {
                    report.Issue(RemovalRecords.SkippedKind, $"{name}: allowed '{label}' in {term.Name} skipped: {RemovalRecords.Describe(ra)}",
                        ReferenceImporter.Source);
                    continue;
                }
                report.Count("Allowed by administrator");
                if (existing.Contains((instructor.Id, g.Id))) continue;
                db.Eligibilities.Add(new Eligibility
                {
                    InstructorId = instructor.Id, CourseGroupId = g.Id, Source = EligibilitySource.AllowedByAdmin, TermId = term.Id,
                });
                report.Count("Allowed by administrator added");
            }
        }
        var names = instructors.Values.ToDictionary(i => i.Id, i => i.Name);
        var labelsById = groups.Values.Distinct().ToDictionary(g => g.Id, g => g.Label);
        foreach (var (iid, gid) in existing.Where(e => !wanted.Contains(e)))
            report.Issue(ReferenceImporter.DifferenceKind,
                $"{names.GetValueOrDefault(iid, $"instructor {iid}")}: allowed '{labelsById.GetValueOrDefault(gid, $"course {gid}")}' " +
                $"in {term.Name} is not in the reference file (kept)", ReferenceImporter.Source);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return report;
    }
}
