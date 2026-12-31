using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Infrastructure.Import;

/// <summary>
/// Makes a separate copy of a term under another name, for a scenario that must not touch the term itself (D-79): same
/// kind and academic year, so the same clash groups apply (D-12, D-44). It copies what the solvers and screens read per
/// term: the offering with its sections (sizes, extra seats, provenance, placeholder times and halls), the form answers,
/// unavailable times, term eligibility and the administrator's removals of that term, and the imported manual draft
/// with its locks (as a Draft), so a run is hinted the same way (FR-034). Not copied: the other versions, runs, status
/// history, deactivated sections (D-52, D-83) and the administrator's eligibility choices (D-61), which are history of the source term. Writes nothing
/// to the source term. The new term is not a "new term" in the sense of FR-050: nothing is carried over or pre-filled.
/// </summary>
public sealed class TermCopier(TimetablingDbContext db)
{
    public sealed record Result(Term Term, int Offerings, int Sections, int Preferences, int Unavailabilities, int Eligibilities, int Removals, int Versions, int Assignments);

    public async Task<Result> CopyAsync(Term source, string name, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("The new term needs a name.", nameof(name));
        if (await db.Terms.AnyAsync(t => t.Name == name, ct)) throw new InvalidOperationException($"There is already a term '{name}'.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var term = new Term { Name = name.Trim(), Kind = source.Kind, AcademicYearStart = source.AcademicYearStart };
        db.Terms.Add(term);
        await db.SaveChangesAsync(ct);

        var offerings = await db.Offerings.AsNoTracking().Include(o => o.Sections).ThenInclude(s => s.Placeholder).AsSplitQuery()
            .Where(o => o.TermId == source.Id).OrderBy(o => o.Id).ToListAsync(ct);
        // D-83: a deactivated section is not carried into a new term, nor is a course that has no other section.
        offerings.RemoveAll(o => o.Sections.RemoveAll(s => !s.IsActive) > 0 && o.Sections.Count == 0);
        var copies = offerings.ToDictionary(o => o.Id, o => new Offering
        {
            TermId = term.Id, CourseGroupId = o.CourseGroupId,
            Sections = o.Sections.OrderBy(s => s.Number).Select(s => new Section
            {
                Number = s.Number, PlanningSize = s.PlanningSize, CapacityOverride = s.CapacityOverride, Provenance = Copy(s.Provenance),
                Placeholder = s.Placeholder is { } e
                    ? new PlaceholderEvent { DayPatternId = e.DayPatternId, StartSlot = e.StartSlot, SessionSlot = e.SessionSlot, HallId = e.HallId }
                    : null,
            }).ToList(),
        });
        db.Offerings.AddRange(copies.Values);

        var prefs = await db.InstructorPreferences.AsNoTracking().Where(p => p.TermId == source.Id).OrderBy(p => p.Id).ToListAsync(ct);
        db.InstructorPreferences.AddRange(prefs.Select(p => new InstructorPreference
        {
            InstructorId = p.InstructorId, TermId = term.Id, PreferredSlots = [.. p.PreferredSlots], OkWithSaturday = p.OkWithSaturday,
            Priority = p.Priority, CarriedFromTermId = p.CarriedFromTermId, SubmittedAt = p.SubmittedAt, Provenance = Copy(p.Provenance),
        }));
        var unavailable = await db.InstructorUnavailabilities.AsNoTracking().Where(u => u.TermId == source.Id).OrderBy(u => u.Id).ToListAsync(ct);
        db.InstructorUnavailabilities.AddRange(unavailable.Select(u => new InstructorUnavailability
        {
            InstructorId = u.InstructorId, TermId = term.Id, Day = u.Day, SlotIndex = u.SlotIndex, Approved = u.Approved, Rejected = u.Rejected,
        }));
        // Eligibility without a term applies to every term already (HC-009), so only the term's own entries are copied.
        var eligibility = await db.Eligibilities.AsNoTracking().Where(e => e.TermId == source.Id).OrderBy(e => e.Id).ToListAsync(ct);
        db.Eligibilities.AddRange(eligibility.Select(e => new Eligibility
        {
            InstructorId = e.InstructorId, CourseGroupId = e.CourseGroupId, Source = e.Source, TermId = term.Id, CarriedFromTermId = e.CarriedFromTermId,
        }));
        var removed = await db.RemovedImportItems.AsNoTracking().Where(r => r.TermId == source.Id).OrderBy(r => r.Id).ToListAsync(ct);
        db.RemovedImportItems.AddRange(removed.Select(r => new RemovedImportItem
        {
            Kind = r.Kind, CourseGroupId = r.CourseGroupId, Code = r.Code, HallId = r.HallId, InstructorId = r.InstructorId, TermId = term.Id,
            CarriedFromTermId = r.CarriedFromTermId, TickedInForm = r.TickedInForm, RemovedBy = r.RemovedBy, RemovedAt = r.RemovedAt,
        }));
        await db.SaveChangesAsync(ct);

        // The imported manual draft, section by section (offering + number), so the run's hint and locks are the same.
        var sectionMap = offerings.SelectMany(o => o.Sections.Select(s => (Old: s.Id, New: copies[o.Id].Sections.Single(x => x.Number == s.Number).Id)))
            .ToDictionary(x => x.Old, x => x.New);
        var drafts = await db.TimetableVersions.AsNoTracking().Include(v => v.Assignments.Where(a => a.Section!.IsActive))
            .Where(v => v.TermId == source.Id && v.Origin == VersionOrigin.Import).OrderBy(v => v.CreatedAt).ToListAsync(ct);
        foreach (var v in drafts)
            db.TimetableVersions.Add(new TimetableVersion
            {
                Id = Guid.NewGuid(), TermId = term.Id, Name = $"{v.Name} (copied from {source.Name})", Status = VersionStatus.Draft,
                Origin = VersionOrigin.Import, CreatedAt = DateTimeOffset.UtcNow,
                Assignments = v.Assignments.OrderBy(a => a.Id).Select(a => new Assignment
                {
                    SectionId = sectionMap[a.SectionId], DayPatternId = a.DayPatternId, StartSlot = a.StartSlot, SessionSlot = a.SessionSlot,
                    HallId = a.HallId, InstructorId = a.InstructorId, LockTime = a.LockTime, LockHall = a.LockHall, LockInstructor = a.LockInstructor,
                }).ToList(),
            });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new(term, copies.Count, copies.Values.Sum(o => o.Sections.Count), prefs.Count, unavailable.Count, eligibility.Count, removed.Count,
            drafts.Count, drafts.Sum(v => v.Assignments.Count));
    }

    /// <summary>
    /// Deletes a copy made by <see cref="CopyAsync"/> with everything that belongs to it alone: versions (assignments, status
    /// history), runs, offering (sections, placeholder times), form answers, unavailable times, term eligibility, removals and
    /// choices. Course groups and clash groups are shared by all terms and stay. Refused for the source term, and when
    /// another term refers to it (carried-over answers, D-55) or a version of another term uses one of its sections.
    /// </summary>
    public async Task DeleteCopyAsync(Term copy, Term source, CancellationToken ct = default)
    {
        if (copy.Id == source.Id) throw new InvalidOperationException("The source term is never deleted (D-79).");
        var id = copy.Id;
        if (await db.Eligibilities.AnyAsync(e => e.CarriedFromTermId == id && e.TermId != id, ct)
            || await db.InstructorPreferences.AnyAsync(p => p.CarriedFromTermId == id && p.TermId != id, ct)
            || await db.RemovedImportItems.AnyAsync(r => r.CarriedFromTermId == id && r.TermId != id, ct)
            || await db.Assignments.AnyAsync(a => db.Offerings.Any(o => o.TermId == id && o.Sections.Any(s => s.Id == a.SectionId))
                                                  && !db.TimetableVersions.Any(v => v.Id == a.VersionId && v.TermId == id), ct))
            throw new InvalidOperationException($"Another term refers to '{copy.Name}', so it is not deleted.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.TimetableVersions.Where(v => v.TermId == id).ExecuteDeleteAsync(ct);   // assignments and status history cascade
        await db.Runs.Where(r => r.TermId == id).ExecuteDeleteAsync(ct);
        await db.Offerings.Where(o => o.TermId == id).ExecuteDeleteAsync(ct);   // sections and placeholder times cascade
        await db.InstructorPreferences.Where(p => p.TermId == id).ExecuteDeleteAsync(ct);
        await db.InstructorUnavailabilities.Where(u => u.TermId == id).ExecuteDeleteAsync(ct);
        await db.Eligibilities.Where(e => e.TermId == id).ExecuteDeleteAsync(ct);
        await db.EligibilityChoices.Where(e => e.TermId == id).ExecuteDeleteAsync(ct);
        await db.RemovedImportItems.Where(r => r.TermId == id).ExecuteDeleteAsync(ct);
        await db.Terms.Where(t => t.Id == id).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static Provenance? Copy(Provenance? p) => p is null ? null
        : new Provenance { SourceFile = p.SourceFile, SourceSheet = p.SourceSheet, SourceCell = p.SourceCell, ImportedAt = p.ImportedAt };
}
