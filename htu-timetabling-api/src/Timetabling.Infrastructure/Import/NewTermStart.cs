using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Infrastructure.Import;

/// <summary>
/// The eligible courses and form answers a new term starts with, pre-filled or not (D-55, D-61; D-23, D-29, HC-009):
/// <list type="bullet">
/// <item>taught before, from the imported and Published timetables of earlier terms;</item>
/// <item>admin-allowed courses, from the same kind of term one year earlier, or without one from the latest earlier term;</item>
/// <item>form answers (ticked courses and preferences) of each instructor's latest earlier term, marked with that term.
/// Unavailable times are not carried over;</item>
/// <item>the administrator's latest choice per instructor and course, by date and time and whichever term it was made in:
/// a removed course stays out, and a course that was removed and added again later comes back.</item>
/// </list>
/// Only missing entries are added; whatever the term already has is kept.
/// </summary>
public sealed class NewTermStart(TimetablingDbContext db)
{
    /// <summary>Entries added. <c>SkippedRemoved</c>: courses left out because the administrator removed them.</summary>
    public sealed record Result(int TaughtBefore, int AllowedByAdmin, int TickedCourses, int InstructorsWithCarriedAnswers, int SkippedRemoved);

    private readonly EligibilityBuilder builder = new(db);

    /// <summary>For a term that was just created and saved. Adds the entries to the context; the caller saves them.</summary>
    public async Task<Result> CreatedAsync(Term term, CancellationToken ct = default)
    {
        var earlier = await EarlierAsync(term, ct);
        var allowedFrom = earlier.FirstOrDefault(t => t.Kind == term.Kind && t.AcademicYearStart == term.AcademicYearStart - 1) ?? earlier.FirstOrDefault();
        return await AddAsync(term, allowedFrom, earlier, allowedOnly: false, ct);
    }

    /// <summary>
    /// For a term that is being pre-filled from <paramref name="source"/>. The term got its start when it was created, so
    /// only admin-allowed courses of the source that are still missing are added. A term created before D-61 has no
    /// start yet and gets all of it. Adds the entries to the context; the caller saves them together with the offering.
    /// </summary>
    public async Task<Result> PrefilledAsync(Term term, Term source, CancellationToken ct = default)
    {
        var started = await db.Eligibilities.AnyAsync(e => e.TermId == term.Id && (e.CarriedFromTermId != null || e.Source == EligibilitySource.TaughtBefore), ct)
                      || await db.InstructorPreferences.AnyAsync(p => p.TermId == term.Id && p.CarriedFromTermId != null, ct)
                      || await db.RemovedImportItems.AnyAsync(r => r.TermId == term.Id && r.CarriedFromTermId != null, ct);
        return await AddAsync(term, source, await EarlierAsync(term, ct), allowedOnly: started, ct);
    }

    /// <summary>The terms before this one, latest first.</summary>
    private Task<List<Term>> EarlierAsync(Term term, CancellationToken ct) =>
        builder.EarlierTerms(term).AsNoTracking().OrderByDescending(t => t.AcademicYearStart).ThenByDescending(t => t.Kind).ToListAsync(ct);

    private async Task<Result> AddAsync(Term term, Term? allowedFrom, List<Term> earlier, bool allowedOnly, CancellationToken ct)
    {
        var existing = (await db.Eligibilities.AsNoTracking().Where(e => e.TermId == term.Id).ToListAsync(ct))
            .Select(e => (e.InstructorId, e.CourseGroupId, e.Source)).ToHashSet();
        var eligibleHere = existing.Select(e => (e.InstructorId, e.CourseGroupId)).ToHashSet();
        var removedHere = (await db.RemovedImportItems.Where(r => r.Kind == RemovedItemKind.EligibleCourse && r.TermId == term.Id)
            .Select(r => new { r.InstructorId, r.CourseGroupId }).ToListAsync(ct)).Select(r => (r.InstructorId!.Value, r.CourseGroupId)).ToHashSet();

        // D-61: the latest choice wins. A course this term already has is never taken away, and one removed in this term stays out.
        var choices = (await db.EligibilityChoices.AsNoTracking().ToListAsync(ct)).GroupBy(c => (c.InstructorId, c.CourseGroupId))
            .Select(g => (Latest: g.OrderBy(c => c.MadeAt).ThenBy(c => c.Id).Last(), EverRemoved: g.Any(c => !c.Allowed))).ToList();
        var removedElsewhere = choices.Where(c => !c.Latest.Allowed).Select(c => c.Latest)
            .Where(c => !eligibleHere.Contains((c.InstructorId, c.CourseGroupId)) && !removedHere.Contains((c.InstructorId, c.CourseGroupId)))
            .ToDictionary(c => (c.InstructorId, c.CourseGroupId));

        var skipped = new HashSet<(int, int)>();
        int Add(IEnumerable<(int InstructorId, int CourseGroupId, int? From)> entries, EligibilitySource kind)
        {
            var added = 0;
            foreach (var (instructor, course, from) in entries)
            {
                if (removedHere.Contains((instructor, course)) || removedElsewhere.ContainsKey((instructor, course)))
                {
                    skipped.Add((instructor, course));
                    continue;
                }
                if (!existing.Add((instructor, course, kind))) continue;
                db.Eligibilities.Add(new Eligibility
                {
                    InstructorId = instructor, CourseGroupId = course, Source = kind, TermId = term.Id, CarriedFromTermId = from,
                });
                added++;
            }
            return added;
        }

        var allowed = allowedFrom is null ? 0 : Add((await db.Eligibilities.AsNoTracking()
                .Where(e => e.TermId == allowedFrom.Id && e.Source == EligibilitySource.AllowedByAdmin).ToListAsync(ct))
            .Select(e => (e.InstructorId, e.CourseGroupId, e.CarriedFromTermId ?? (int?)allowedFrom.Id)), EligibilitySource.AllowedByAdmin);
        int taught = 0, ticked = 0, answers = 0;
        if (!allowedOnly)
        {
            // Removed once and added again later, in any term. A course only ever allowed in a term that is not
            // allowedFrom is not taken over: D-61 takes admin-allowed courses from one term.
            allowed += Add(choices.Where(c => c.Latest.Allowed && c.EverRemoved)
                .Select(c => (c.Latest.InstructorId, c.Latest.CourseGroupId, (int?)c.Latest.TermId)), EligibilitySource.AllowedByAdmin);
            taught = Add((await builder.TaughtBeforeAsync(term, ct)).Select(p => (p.InstructorId, p.CourseGroupId, (int?)null)),
                EligibilitySource.TaughtBefore);
            (ticked, answers) = await AddAnswersAsync(term, earlier, entries => Add(entries, EligibilitySource.Ticked), ct);
        }

        // The Instructors screen shows why a course is left out: removed in which term, by whom and when (D-61).
        foreach (var (pair, choice) in removedElsewhere.Where(r => !allowedOnly || skipped.Contains(r.Key)))
            db.RemovedImportItems.Add(new RemovedImportItem
            {
                Kind = RemovedItemKind.EligibleCourse, InstructorId = pair.InstructorId, CourseGroupId = pair.CourseGroupId, TermId = term.Id,
                RemovedBy = choice.MadeBy, RemovedAt = choice.MadeAt, CarriedFromTermId = choice.TermId,
            });
        return new Result(taught, allowed, ticked, answers, skipped.Count);
    }

    /// <summary>
    /// Form answers of the latest earlier term in which the instructor has answers (one preference row per answered
    /// form). Answers that were themselves carried over keep the term in which they were given (D-55).
    /// </summary>
    private async Task<(int Ticked, int Instructors)> AddAnswersAsync(Term term, List<Term> earlier,
        Func<IEnumerable<(int InstructorId, int CourseGroupId, int? From)>, int> addTicks, CancellationToken ct)
    {
        var order = earlier.Select((t, i) => (t.Id, i)).ToDictionary(x => x.Id, x => x.i);   // 0 = latest
        var earlierIds = order.Keys.ToList();
        var answeredHere = (await db.InstructorPreferences.Where(p => p.TermId == term.Id).Select(p => p.InstructorId).ToListAsync(ct)).ToHashSet();
        var latest = (await db.InstructorPreferences.AsNoTracking().Where(p => earlierIds.Contains(p.TermId)).ToListAsync(ct))
            .Where(p => !answeredHere.Contains(p.InstructorId))
            .GroupBy(p => p.InstructorId).Select(g => g.MinBy(p => order[p.TermId])!).ToList();
        var ticks = (await db.Eligibilities.AsNoTracking()
                .Where(e => e.Source == EligibilitySource.Ticked && e.TermId != null && earlierIds.Contains(e.TermId.Value)).ToListAsync(ct))
            .ToLookup(e => (e.InstructorId, e.TermId!.Value));
        var ticked = 0;
        foreach (var p in latest)
        {
            var from = p.CarriedFromTermId ?? p.TermId;
            db.InstructorPreferences.Add(new InstructorPreference
            {
                InstructorId = p.InstructorId, TermId = term.Id, CarriedFromTermId = from,
                PreferredSlots = [.. p.PreferredSlots], OkWithSaturday = p.OkWithSaturday, Priority = p.Priority,
                Provenance = p.Provenance is not { } s ? null : new Provenance
                {
                    SourceFile = s.SourceFile, SourceSheet = s.SourceSheet, SourceCell = s.SourceCell, ImportedAt = s.ImportedAt,   // DATA-003
                },
            });
            ticked += addTicks(ticks[(p.InstructorId, p.TermId)].Select(e => (e.InstructorId, e.CourseGroupId, (int?)from)));
        }
        return (ticked, latest.Count);
    }
}
