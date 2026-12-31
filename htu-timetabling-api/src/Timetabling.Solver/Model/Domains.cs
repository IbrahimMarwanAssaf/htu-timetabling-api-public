namespace Timetabling.Solver.Model;

/// <summary>
/// The values a section may take, shared by CP-SAT, the GA and the manual-move check (cp-sat-timetabling skill §1,
/// NFR-006): allowed time options (HC-012, HC-013, HC-020), halls (HC-004, HC-021…HC-023; online sections use no
/// hall, HC-028) and instructors (eligible ones, HC-009, plus null = unassigned, FR-058). With locks applied, a locked
/// part keeps only its locked value (HC-014); a locked value outside the domain leaves that part empty, which the
/// solvers report as infeasible. A placeholder (HC-029) has one hall option, the assigned hall or none, and no instructor;
/// its agreed time is its only time (D-09). Bootcamp has its own two patterns (HC-027).
/// </summary>
public sealed record SectionDomain(
    SectionInfo Section, CourseInfo Course, IReadOnlyList<StartOption> Times, IReadOnlyList<int?> Halls,
    IReadOnlyList<int?> Instructors)
{
    public bool IsEmpty => Times.Count == 0 || Halls.Count == 0 || Instructors.Count == 0;
}

/// <summary>A value outside a section's domain, with the rule that excludes it (NFR-014).</summary>
public sealed record DomainProblem(string RuleId, string Message);

public static class Domains
{
    /// <summary>Domains of all sections in <see cref="ProblemInstance.Sections"/> order.</summary>
    public static SectionDomain[] Build(ProblemInstance inst, bool applyLocks = true)
    {
        var courses = inst.Courses.ToDictionary(c => c.Id);
        return inst.Sections.Select(s => For(inst, s, courses[s.CourseId], applyLocks)).ToArray();
    }

    public static SectionDomain For(ProblemInstance inst, SectionInfo s, CourseInfo c, bool applyLocks = true)
    {
        var times = inst.Patterns.Where(p => p.Allowed && p.IsBootcamp == c.IsBootcamp)                      // HC-012, HC-027
            .SelectMany(p => Enumerable.Range(1, Math.Max(0, inst.SlotCount - c.MeetingSlots + 1)), (p, k) => (p, k))
            .SelectMany(x => Sessions(inst, c), (x, session) => new StartOption(x.p.Id, x.k, session))
            .ToList();
        if (c.IsPlaceholder) return Placeholder(inst, s, c, times, applyLocks);
        List<int?> halls = c.IsOnline
            ? [null]
            : inst.Halls.Where(h => HallFits(s, c, h)).Select(h => (int?)h.Id).ToList();
        List<int?> instructors = [.. inst.Instructors.Where(i => i.EligibleCourseIds.Contains(c.Id)).Select(i => (int?)i.Id), null];

        if (applyLocks && inst.Locks.TryGetValue(s.Id, out var l))
        {
            if (l.Time) times = times.Contains(l.StartOption) ? [l.StartOption] : [];
            if (l.Hall && !c.IsOnline) halls = halls.Contains(l.HallId) ? [l.HallId] : [];   // the hall of an online section is ignored (D-68)
            if (l.Instructor) instructors = instructors.Contains(l.InstructorId) ? [l.InstructorId] : [];
        }
        return new SectionDomain(s, c, times, halls, instructors);
    }

    /// <summary>Bootcamp: any slot for the 1-hour session, independent of the blocks (HC-027). Others have no session.</summary>
    private static IEnumerable<int?> Sessions(ProblemInstance inst, CourseInfo c) =>
        c.IsBootcamp ? Enumerable.Range(1, inst.SlotCount).Select(k => (int?)k) : [null];

    /// <summary>HC-029: hall and instructor follow from the placeholder's data, so only a lock on a proposed time matters.</summary>
    private static SectionDomain Placeholder(ProblemInstance inst, SectionInfo s, CourseInfo c, List<StartOption> times, bool applyLocks)
    {
        var fixedTime = s.AgreedTime ?? (applyLocks && inst.Locks.TryGetValue(s.Id, out var l) && l.Time ? l.StartOption : null);
        if (fixedTime is { } t) times = times.Contains(t) ? [t] : [];
        List<int?> halls = s.AssignedHallId is not { } id ? [null]
            : inst.Halls.Any(h => h.Id == id && HallFits(s, c, h)) ? [id] : [];
        return new SectionDomain(s, c, times, halls, [null]);
    }

    private static bool HallFits(SectionInfo s, CourseInfo c, HallInfo h) =>
        h.Capacity >= s.Size                                                   // HC-004
        && (!c.NeedsComputers || h.HasComputers)                               // HC-023 (HC-005)
        && (c.FixedHallIds.Count == 0 || c.FixedHallIds.Contains(h.Id));       // HC-021, HC-022

    /// <summary>
    /// Why a time is outside the section's domain: HC-012 pattern not allowed, HC-013/HC-020 slots, HC-027 Bootcamp
    /// pattern or session, HC-014 a time agreed with the other school (D-09).
    /// </summary>
    public static IEnumerable<DomainProblem> CheckTime(ProblemInstance inst, SectionInfo s, CourseInfo c, StartOption time)
    {
        var (patternId, start, session) = time;
        var p = inst.Patterns.FirstOrDefault(x => x.Id == patternId);
        if (p is not { Allowed: true })
            yield return new DomainProblem("HC-012", $"Day pattern {p?.Code ?? patternId.ToString()} is not allowed in this term.");
        else if (p.IsBootcamp != c.IsBootcamp)
            yield return new DomainProblem(c.IsBootcamp ? "HC-027" : "HC-012", c.IsBootcamp
                ? $"{c.Label} must use a Bootcamp pattern, not {p.Code}."
                : $"Day pattern {p.Code} is only for Bootcamp, not for {c.Label}.");
        if (c.IsBootcamp ? session is not { } k || k < 1 || k > inst.SlotCount : session is not null)
            yield return new DomainProblem("HC-027", c.IsBootcamp
                ? $"{c.Label} needs a slot from 1 to {inst.SlotCount} for its 1-hour session."
                : $"Only Bootcamp has a separate 1-hour session; {c.Label} has none.");
        if (s.AgreedTime is { } agreed && time != agreed)
            yield return new DomainProblem("HC-014", $"The time of {c.Label} {s.Number} is agreed with the other school and locked; change it in the placeholder data (D-09).");
        var last = start + c.MeetingSlots - 1;
        if (start < 1 || last > inst.SlotCount)
            yield return new DomainProblem("HC-013", c.MeetingSlots > 1
                ? $"{c.Label} needs {c.MeetingSlots} consecutive slots; slots {start}–{last} are outside 1–{inst.SlotCount}."
                : $"Slot {start} is outside 1–{inst.SlotCount}.");
    }

    /// <summary>Why a hall is outside the section's domain (HC-004, HC-021, HC-022, HC-023, HC-028).</summary>
    public static IEnumerable<DomainProblem> CheckHall(ProblemInstance inst, SectionInfo s, CourseInfo c, int? hallId)
    {
        if (c.IsPlaceholder)
        {
            if (hallId != s.AssignedHallId)
                yield return new DomainProblem("HC-029", $"{c.Label} {s.Number} is taught by another school; its hall is set in the placeholder data.");
            yield break;
        }
        if (c.IsOnline)
        {
            if (hallId is not null) yield return new DomainProblem("HC-028", $"{c.Label} is online and uses no hall.");
            yield break;
        }
        if (hallId is null)
        {
            yield return new DomainProblem("HC-028", $"Only online sections are held without a hall; {c.Label} is not online.");
            yield break;
        }
        var h = inst.Halls.FirstOrDefault(x => x.Id == hallId);
        if (h is null) yield break;   // unknown or inactive hall: request validation, not a rule
        if (h.Capacity < s.Size)
            yield return new DomainProblem("HC-004", $"{c.Label} {s.Number}: {s.Size} students, {h.Code} has {h.Capacity} seats.");
        if (c.FixedHallIds.Count > 0 && !c.FixedHallIds.Contains(h.Id))
            yield return new DomainProblem(c.Label == "IoT" ? "HC-022" : "HC-021", $"{c.Label} must use its fixed halls, not {h.Code}.");
        if (c.NeedsComputers && !h.HasComputers)
            yield return new DomainProblem("HC-023", $"{c.Label} needs computers; {h.Code} has none.");
    }

    /// <summary>Why an instructor is outside the section's domain (HC-009). Null = unassigned, always allowed (FR-058).</summary>
    public static IEnumerable<DomainProblem> CheckInstructor(ProblemInstance inst, CourseInfo c, int? instructorId)
    {
        if (instructorId is null) yield break;
        if (c.IsPlaceholder)
        {
            yield return new DomainProblem("HC-029", $"{c.Label} is taught by another school and has no SCI instructor (D-09).");
            yield break;
        }
        var i = inst.Instructors.FirstOrDefault(x => x.Id == instructorId);
        if (i is null) yield break;   // unknown or inactive instructor: request validation, not a rule
        if (!i.EligibleCourseIds.Contains(c.Id))
            yield return new DomainProblem("HC-009", $"{i.Name} is not eligible for {c.Label} (D-23).");
    }
}
