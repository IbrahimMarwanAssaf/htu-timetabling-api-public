namespace Timetabling.Domain.Entities;

/// <summary>Maximum sections and distinct subjects per term for a rank (spec §12.4, D-21).</summary>
public class RankLimit
{
    public Rank Rank { get; set; }
    public int MaxSections { get; set; }
    public int MaxSubjects { get; set; }
}

/// <summary>An instructor (FR-013, FR-051).</summary>
public class Instructor
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public Rank Rank { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>Starts as "not available" unless the instructor has a section in the Summer 2026 timetable (D-22, D-56).</summary>
    public bool AvailableInSummer { get; set; }
    /// <summary>Where <see cref="AvailableInSummer"/> came from (D-56); null = no import has set it yet.</summary>
    public SummerAvailabilitySource? SummerAvailabilitySource { get; set; }
    /// <summary>Per-person overrides by the administrator (FR-055); null = rank default.</summary>
    public int? MaxSectionsOverride { get; set; }
    public int? MaxSubjectsOverride { get; set; }
    public int? MinSectionsOverride { get; set; }
    public List<InstructorAlias> Aliases { get; set; } = [];
}

public class InstructorAlias
{
    public int Id { get; set; }
    public int InstructorId { get; set; }
    public string Alias { get; set; } = "";
}

/// <summary>Soft preferences from the form for one term (SC-001…SC-004, D-25, D-29).</summary>
public class InstructorPreference
{
    public int Id { get; set; }
    public int InstructorId { get; set; }
    public Instructor? Instructor { get; set; }
    public int TermId { get; set; }
    /// <summary>Preferred slot indexes (1–6).</summary>
    public List<int> PreferredSlots { get; set; } = [];
    public bool OkWithSaturday { get; set; } = true;
    public PreferencePriority Priority { get; set; } = PreferencePriority.Time;
    /// <summary>
    /// The earlier term these provisional answers come from (D-29, D-55); null = the instructor answered for this term.
    /// </summary>
    public int? CarriedFromTermId { get; set; }
    /// <summary>When the instructor last sent the form in the system (FR-048); null for imported and carried-over answers.</summary>
    public DateTimeOffset? SubmittedAt { get; set; }
    public Provenance? Provenance { get; set; }
}

/// <summary>
/// An unavailable time, hard once the administrator approved it (HC-006, D-25). A time the instructor asks for in the form
/// has <see cref="Approved"/> = false and has no effect on evaluation, runs or submitting until then (FR-048, D-83).
/// </summary>
public class InstructorUnavailability
{
    public int Id { get; set; }
    public int InstructorId { get; set; }
    public int TermId { get; set; }
    public TeachingDays Day { get; set; }
    public int SlotIndex { get; set; }
    public bool Approved { get; set; }
    /// <summary>The administrator said no (D-84). The time counts nowhere; it is kept so the instructor sees the answer.</summary>
    public bool Rejected { get; set; }
}

/// <summary>An instructor may teach a course group (HC-009, D-23).</summary>
public class Eligibility
{
    public int Id { get; set; }
    public int InstructorId { get; set; }
    public Instructor? Instructor { get; set; }
    public int CourseGroupId { get; set; }
    public EligibilitySource Source { get; set; }
    /// <summary>Ticked courses are per term; taught-before and admin entries may be term-specific too.</summary>
    public int? TermId { get; set; }
    /// <summary>
    /// The earlier term a ticked or admin-allowed course was carried over from (D-55); null = entered for this term.
    /// </summary>
    public int? CarriedFromTermId { get; set; }
}
