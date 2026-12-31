using System.Text.Json.Serialization;
using Timetabling.Domain;
using Timetabling.Solver.Evaluation;

namespace Timetabling.Solver.Model;

/// <summary>
/// Immutable snapshot of one term's timetabling problem (aspnet-core-api skill: the solver never touches EF Core).
/// Built from the database by <c>Infrastructure/Solving/ProblemInstanceBuilder</c>; used by the shared evaluator,
/// CP-SAT and the GA alike (NFR-006).
/// </summary>
public sealed record ProblemInstance(
    TermKind TermKind,
    int SlotCount,
    IReadOnlyList<PatternInfo> Patterns,
    IReadOnlyList<HallInfo> Halls,
    IReadOnlyList<CourseInfo> Courses,
    IReadOnlyList<SectionInfo> Sections,
    IReadOnlyList<InstructorInfo> Instructors,
    IReadOnlyList<ClashGroupInfo> ClashGroups,
    IReadOnlyDictionary<string, RuleConfig> Rules)
{
    /// <summary>Slot index of the overflow slot (D-03, SC-014): slot 6, 16:00–17:30, unless the administrator chose another (FR-015).</summary>
    public int OverflowSlot { get; init; } = 6;

    /// <summary>Start of the overflow slot, for messages only; not part of the data fingerprint (D-58).</summary>
    [JsonIgnore]
    public string OverflowStart { get; init; } = "16:00";

    /// <summary>
    /// Locked time, hall and/or instructor per section, taken from a base version (HC-014, FR-034, FR-035, D-27).
    /// Optimisation must not change a locked value; the evaluator reports a change as HC-014. Empty = no locks.
    /// </summary>
    public IReadOnlyDictionary<int, SectionLock> Locks { get; init; } = new Dictionary<int, SectionLock>();

    /// <summary>
    /// Placements of the version a 'Re-optimise from this version' run started from, by section (SC-013, D-59, FR-034).
    /// Null in every other run: then nothing counts as a change.
    /// </summary>
    public IReadOnlyDictionary<int, Placement>? StartingVersion { get; init; }

    /// <summary>The sections of online courses; a hall written for one is ignored (HC-028, D-68).</summary>
    public IReadOnlySet<int> OnlineSectionIds()
    {
        var online = Courses.Where(c => c.IsOnline).Select(c => c.Id).ToHashSet();
        return Sections.Where(s => online.Contains(s.CourseId)).Select(s => s.Id).ToHashSet();
    }

    /// <summary>
    /// This snapshot for a run that re-optimises from <paramref name="start"/> (D-59): every change costs
    /// <paramref name="changeWeight"/>. The weight belongs to the run, not to the constraint template.
    /// </summary>
    public ProblemInstance ReoptimisedFrom(Timetable start, int changeWeight) => this with
    {
        StartingVersion = start.Placements.ToDictionary(p => p.SectionId),
        Rules = new Dictionary<string, RuleConfig>(Rules) { [MinimalChange.RuleId] = new(true, changeWeight) },
    };
}

/// <summary>
/// The locked parts of one section's placement (HC-014, FR-035): the flags say what is locked, the values are the
/// base version's. A null hall is "no hall" (online, HC-028); a null instructor is "unassigned" (FR-058).
/// </summary>
public sealed record SectionLock(
    int SectionId, bool Time, bool Hall, bool Instructor, int PatternId, int StartSlot, int? HallId, int? InstructorId)
{
    /// <summary>Part of the time of a Bootcamp section (HC-027); null otherwise.</summary>
    public int? SessionSlot { get; init; }
    public StartOption StartOption => new(PatternId, StartSlot, SessionSlot);
    public bool Any => Time || Hall || Instructor;
}

/// <summary>A day pattern (D-04); <see cref="Allowed"/> = usable in this term (HC-012, HC-020).</summary>
public sealed record PatternInfo(int Id, string Code, TeachingDays Days, bool Allowed)
{
    /// <summary>Only for the two Bootcamp patterns (HC-027, D-06): the day of the 1-hour session; <see cref="Days"/> are the block days.</summary>
    public TeachingDays SessionDay { get; init; }
    public bool IsBootcamp => SessionDay != TeachingDays.None;

    /// <summary>All day and slot cells of a section on this pattern: its meetings, and the Bootcamp session in one slot.</summary>
    public IEnumerable<(TeachingDays Day, int Slot)> Cells(int start, int length, int? sessionSlot)
    {
        foreach (var day in Evaluation.Rules.Days(Days))
            for (var k = start; k < start + length; k++) yield return (day, k);
        if (IsBootcamp && sessionSlot is { } s) yield return (SessionDay, s);
    }
}

/// <summary>
/// One possible time of a section: day pattern and first slot, plus for Bootcamp the slot of the 1-hour session, which
/// may differ from the slots of the blocks (HC-027). <see cref="SessionSlot"/> is null for every other course.
/// </summary>
public readonly record struct StartOption(int PatternId, int Start, int? SessionSlot = null)
{
    public static implicit operator StartOption((int PatternId, int Start) t) => new(t.PatternId, t.Start);
}

public sealed record HallInfo(int Id, string Code, int Capacity, bool HasComputers);

/// <summary>A course group (D-13): one section serves all its codes.</summary>
public sealed record CourseInfo(
    int Id, string Label, int SectionLimit, bool NeedsComputers, bool IsOnline, int MeetingSlots,
    IReadOnlySet<int> FixedHallIds)
{
    /// <summary>Taught by another school (HC-029, D-09): no SCI instructor, a hall only if assigned, blocks its clash groups.</summary>
    public bool IsPlaceholder { get; init; }
    /// <summary>Meets on a Bootcamp pattern: two blocks and one session (HC-027, D-06).</summary>
    public bool IsBootcamp { get; init; }
}

/// <summary>A section; <see cref="Size"/> is the planning size or the course's section limit (D-11, D-20); 0 = unknown, placeholders only.</summary>
public sealed record SectionInfo(int Id, int CourseId, int Number, int Size, int CapacityOverride)
{
    /// <summary>Placeholder only (D-09a): the time agreed with the other school, always locked. Null = the system proposes one (D-09b).</summary>
    public StartOption? AgreedTime { get; init; }
    /// <summary>Placeholder only (HC-029): the hall the administrator assigned; null = no hall.</summary>
    public int? AssignedHallId { get; init; }
}

public sealed record InstructorInfo(
    int Id, string Name, Rank Rank, int MaxSections, int MaxSubjects, int MinSections,
    IReadOnlySet<int> TickedCourseIds,
    IReadOnlySet<int> EligibleCourseIds,
    PreferenceInfo? Preference,
    IReadOnlySet<(TeachingDays Day, int Slot)> Unavailable);

/// <summary>Form preferences (SC-001…SC-003, D-25).</summary>
public sealed record PreferenceInfo(IReadOnlySet<int> PreferredSlots, bool OkWithSaturday, PreferencePriority Priority);

/// <summary>
/// An active clash group of the term (D-12, D-15, D-44) with its offered course groups; the required (non-elective)
/// ones are used by SC-018 in the final year, together with the group's placeholders (D-65).
/// </summary>
public sealed record ClashGroupInfo(int Id, string Name, int YearLevel, IReadOnlyList<int> CourseIds, IReadOnlySet<int> RequiredCourseIds);

/// <summary>Template setting of one rule (FR-054, D-26). Weight is null for hard rules.</summary>
public sealed record RuleConfig(bool Enabled, int? Weight);

/// <summary>
/// One section's placement in a timetable (time, hall, instructor). <see cref="SessionSlot"/> is the slot of the Bootcamp
/// session and null for every other section (HC-027).
/// </summary>
public sealed record Placement(int SectionId, int PatternId, int StartSlot, int? HallId, int? InstructorId, int? SessionSlot = null);

/// <summary>A complete or partial timetable to evaluate.</summary>
public sealed record Timetable(IReadOnlyList<Placement> Placements);
