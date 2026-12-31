using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Solver.Model;

namespace Timetabling.Infrastructure.Solving;

/// <summary>
/// Builds the immutable <see cref="ProblemInstance"/> of a term from the database, and loads a timetable version
/// as a <see cref="Timetable"/>. The evaluator, CP-SAT and the GA all start from this snapshot (NFR-006).
/// </summary>
public sealed class ProblemInstanceBuilder(TimetablingDbContext db)
{
    /// <summary>
    /// The term's snapshot with the locks of <paramref name="lockVersionId"/> (HC-014, FR-034, FR-035): every section
    /// with a locked time, hall or instructor in that version keeps that value in optimisation.
    /// </summary>
    public async Task<ProblemInstance> BuildAsync(int termId, int? templateId, Guid? lockVersionId, CancellationToken ct = default)
    {
        var instance = await BuildAsync(termId, templateId, ct);
        return lockVersionId is { } v ? instance with { Locks = await LoadLocksAsync(v, ct) } : instance;
    }

    /// <summary>Locked parts of a version's assignments, keyed by section (HC-014); a deactivated section locks nothing (D-83).</summary>
    public async Task<IReadOnlyDictionary<int, SectionLock>> LoadLocksAsync(Guid versionId, CancellationToken ct = default) =>
        await db.Assignments.AsNoTracking()
            .Where(a => a.VersionId == versionId && a.Section!.IsActive && (a.LockTime || a.LockHall || a.LockInstructor))
            .Select(a => new SectionLock(a.SectionId, a.LockTime, a.LockHall, a.LockInstructor, a.DayPatternId, a.StartSlot, a.HallId, a.InstructorId) { SessionSlot = a.SessionSlot })
            .ToDictionaryAsync(l => l.SectionId, ct);

    /// <summary>
    /// The snapshot for judging an existing version (NFR-006): the active sections plus the deactivated ones this version has.
    /// So deactivating a section changes nothing in the evaluation and A1 to A6 of the versions that have it (D-52, D-83).
    /// </summary>
    public Task<ProblemInstance> BuildForVersionAsync(int termId, int? templateId, Guid versionId, CancellationToken ct = default) =>
        BuildCoreAsync(termId, templateId, versionId, ct);

    /// <summary>The snapshot for a new timetable: deactivated sections are not part of it (D-52, D-83).</summary>
    public Task<ProblemInstance> BuildAsync(int termId, int? templateId = null, CancellationToken ct = default) =>
        BuildCoreAsync(termId, templateId, null, ct);

    private async Task<ProblemInstance> BuildCoreAsync(int termId, int? templateId, Guid? versionId, CancellationToken ct)
    {
        var term = await db.Terms.AsNoTracking().SingleAsync(t => t.Id == termId, ct);
        var summer = term.Kind == TermKind.Summer;

        var halls = await db.Halls.AsNoTracking().Where(h => h.IsActive).OrderBy(h => h.Id)
            .Select(h => new HallInfo(h.Id, h.Code, h.Capacity, h.HasComputers)).ToListAsync(ct);
        var slots = await db.TimeSlots.AsNoTracking().OrderBy(s => s.Index).ToListAsync(ct);

        var offered = await db.Offerings.AsNoTracking().Where(o => o.TermId == termId && o.CourseGroup!.IsTimetabled)   // HC-026
            .Include(o => o.CourseGroup!).ThenInclude(g => g.FixedHalls)
            .Include(o => o.Sections).ThenInclude(s => s.Placeholder)
            .AsSplitQuery()
            .ToListAsync(ct);
        // D-52, D-83: without its deactivated sections. A course that has none left is not offered: it must not be asked
        // for a clash-free section either (HC-024).
        var kept = versionId is not { } v ? []
            : (await db.Assignments.Where(a => a.VersionId == v && !a.Section!.IsActive).Select(a => a.SectionId).ToListAsync(ct)).ToHashSet();
        offered.RemoveAll(o => o.Sections.RemoveAll(s => !s.IsActive && !kept.Contains(s.Id)) > 0 && o.Sections.Count == 0);
        // D-04, HC-012. The Bootcamp patterns (HC-027) are part of the problem only when a Bootcamp is offered, so any other
        // term gives exactly the same snapshot as before they existed (D-41).
        var bootcamp = offered.Any(o => o.CourseGroup!.IsBootcamp);
        var patterns = await db.DayPatterns.AsNoTracking().Where(p => bootcamp || p.SessionDay == TeachingDays.None).OrderBy(p => p.Id)
            .Select(p => new PatternInfo(p.Id, p.Code, p.Days, summer ? p.ForSummer : p.ForFallSpring) { SessionDay = p.SessionDay })
            .ToListAsync(ct);
        // HC-029: what SCI asks of its own halls doesn't apply to a placeholder; its hall is the assigned one or none.
        var courses = offered.Select(o => o.CourseGroup!).Select(g => g.IsPlaceholder
                ? new CourseInfo(g.Id, g.Label, g.SectionLimit, false, false, g.MeetingSlots, new HashSet<int>()) { IsPlaceholder = true, IsBootcamp = g.IsBootcamp }
                : new CourseInfo(g.Id, g.Label, g.SectionLimit, g.NeedsComputers, g.IsOnline, g.MeetingSlots, g.FixedHalls.Select(h => h.Id).ToHashSet()))
            .OrderBy(c => c.Id).ToList();
        var sections = offered.SelectMany(o => o.Sections.Select(s => new SectionInfo(s.Id, o.CourseGroupId, s.Number,
                // D-11, D-20; a placeholder's size is never guessed: 0 = unknown (HC-029).
                s.PlanningSize ?? (o.CourseGroup!.IsPlaceholder ? 0 : o.CourseGroup.SectionLimit), s.CapacityOverride)
            {
                AgreedTime = o.CourseGroup!.IsPlaceholder && s.Placeholder is { DayPatternId: { } pattern, StartSlot: { } start } agreed
                    ? new StartOption(pattern, start, agreed.SessionSlot) : null,                    // D-09a
                AssignedHallId = o.CourseGroup!.IsPlaceholder ? s.Placeholder?.HallId : null,
            }))
            .OrderBy(s => s.Id).ToList();
        var offeredIds = courses.Select(c => c.Id).ToHashSet();

        var limits = await db.RankLimits.AsNoTracking().ToDictionaryAsync(r => r.Rank, ct);
        var eligibility = (await db.Eligibilities.AsNoTracking().Where(e => e.TermId == termId || e.TermId == null).ToListAsync(ct))
            .ToLookup(e => e.InstructorId);
        var prefs = await db.InstructorPreferences.AsNoTracking().Where(p => p.TermId == termId).ToDictionaryAsync(p => p.InstructorId, ct);
        var unavailable = (await db.InstructorUnavailabilities.AsNoTracking().Where(u => u.TermId == termId && u.Approved).ToListAsync(ct))
            .ToLookup(u => u.InstructorId);                                                // HC-006, D-25
        var instructors = (await db.Instructors.AsNoTracking().Where(i => i.IsActive && (!summer || i.AvailableInSummer))
                .OrderBy(i => i.Id).ToListAsync(ct))
            .Select(i => new InstructorInfo(i.Id, i.Name, i.Rank,
                i.MaxSectionsOverride ?? limits[i.Rank].MaxSections,                     // §12.4, D-21, FR-055
                i.MaxSubjectsOverride ?? limits[i.Rank].MaxSubjects,
                summer ? 1 : i.MinSectionsOverride ?? 2,                                  // SC-022; override Fall/Spring only (D-52)
                eligibility[i.Id].Where(e => e.Source == EligibilitySource.Ticked).Select(e => e.CourseGroupId).ToHashSet(),
                eligibility[i.Id].Select(e => e.CourseGroupId).ToHashSet(),               // D-23
                prefs.TryGetValue(i.Id, out var p) ? new PreferenceInfo(p.PreferredSlots.ToHashSet(), p.OkWithSaturday, p.Priority) : null,
                unavailable[i.Id].Select(u => (u.Day, u.SlotIndex)).ToHashSet()))
            .ToList();

        // Required (non-elective) plan courses per plan × program × year level, for SC-018.
        var required = (await db.PlanCourses.AsNoTracking().Where(p => !p.IsElective).ToListAsync(ct))
            .ToLookup(p => (p.Plan, p.Program, p.YearLevel), p => p.CourseGroupId);
        var clashGroups = (await db.ClashGroups.AsNoTracking().Include(c => c.Courses).OrderBy(c => c.Name).ToListAsync(ct))
            .Where(c => ClashGroupSelection.IsActive(c, term))                              // D-12, D-44
            .Select(c => new ClashGroupInfo(c.Id, c.Name, c.YearLevel, c.Courses.Select(g => g.Id).Where(offeredIds.Contains).Order().ToList(),
                required[(c.Plan, c.Program, c.YearLevel)].ToHashSet()))
            .Where(c => c.CourseIds.Count > 0)
            .ToList();

        var template = templateId is null
            ? await db.ConstraintTemplates.AsNoTracking().Include(t => t.Rules).SingleAsync(t => t.IsDefault, ct)
            : await db.ConstraintTemplates.AsNoTracking().Include(t => t.Rules).SingleAsync(t => t.Id == templateId, ct);
        var rules = template.Rules.ToDictionary(r => r.RuleId, r => new RuleConfig(r.Enabled, r.Weight));

        var overflow = slots.SingleOrDefault(s => s.IsOverflow);                             // SC-014, FR-015: the administrator chooses it
        return new ProblemInstance(term.Kind, slots.Count, patterns, halls, courses, sections, instructors, clashGroups, rules)
        {
            OverflowSlot = overflow?.Index ?? 0,
            OverflowStart = overflow?.Start.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "",
        };
    }

    /// <summary>A stored version, complete: also with sections that were deactivated later.</summary>
    public Task<Timetable> LoadVersionAsync(Guid versionId, CancellationToken ct = default) =>
        LoadAsync(db.Assignments.Where(a => a.VersionId == versionId), ct);

    /// <summary>A version as the start of a run (FR-034, SC-013): without the sections that are deactivated now (D-83).</summary>
    public Task<Timetable> LoadStartAsync(Guid versionId, CancellationToken ct = default) =>
        LoadAsync(db.Assignments.Where(a => a.VersionId == versionId && a.Section!.IsActive), ct);

    private static async Task<Timetable> LoadAsync(IQueryable<Assignment> assignments, CancellationToken ct) =>
        new(await assignments.AsNoTracking().OrderBy(a => a.SectionId)
            .Select(a => new Placement(a.SectionId, a.DayPatternId, a.StartSlot, a.HallId, a.InstructorId, a.SessionSlot))
            .ToListAsync(ct));
}
