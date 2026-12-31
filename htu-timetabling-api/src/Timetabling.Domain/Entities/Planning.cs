namespace Timetabling.Domain.Entities;

/// <summary>Courses offered in a term and their number of sections (Offering screen, D-11, FR-050).</summary>
public class Offering
{
    public int Id { get; set; }
    public int TermId { get; set; }
    public int CourseGroupId { get; set; }
    public CourseGroup? CourseGroup { get; set; }
    public List<Section> Sections { get; set; } = [];
}

/// <summary>A section to be scheduled.</summary>
public class Section
{
    public int Id { get; set; }
    public int OfferingId { get; set; }
    /// <summary>Section number as labelled, e.g. 3 in "FoC 3".</summary>
    public int Number { get; set; }
    /// <summary>Expected students; null = use the course's section limit (D-11, D-20).</summary>
    public int? PlanningSize { get; set; }
    /// <summary>Administrator-approved extra seats: 0, 1 or 2 (D-20, FR-055).</summary>
    public int CapacityOverride { get; set; }
    /// <summary>
    /// False = deactivated (D-52, D-83, FR-050): the section stays in the versions that have it, but new runs, new terms and
    /// copies of versions leave it out, and a version that has it can't be submitted or published.
    /// </summary>
    public bool IsActive { get; set; } = true;
    public Provenance? Provenance { get; set; }
    /// <summary>Agreed time and assigned hall of a placeholder section; null for every other section (HC-029).</summary>
    public PlaceholderEvent? Placeholder { get; set; }
}

/// <summary>
/// What the other school decided about one placeholder section (HC-029, D-09, FR-056). With a time it is (a) agreed and
/// locked; without a row or without a time (b) the system proposes one.
/// </summary>
public class PlaceholderEvent
{
    public int SectionId { get; set; }
    public int? DayPatternId { get; set; }
    /// <summary>First slot; set together with <see cref="DayPatternId"/>.</summary>
    public int? StartSlot { get; set; }
    /// <summary>Slot of the Bootcamp 1-hour session (HC-027); null for other placeholders.</summary>
    public int? SessionSlot { get; set; }
    /// <summary>The hall the administrator assigned; null = no SCI hall is used.</summary>
    public int? HallId { get; set; }
}

/// <summary>Named set of rule settings and weights (FR-054, D-28).</summary>
public class ConstraintTemplate
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool IsDefault { get; set; }
    public List<RuleSetting> Rules { get; set; } = [];
}

/// <summary>Enable/disable and weight of one rule (HC-nn / SC-nn) in a template.</summary>
public class RuleSetting
{
    public int Id { get; set; }
    public int TemplateId { get; set; }
    public string RuleId { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Penalty weight for soft rules (D-26); null for hard rules.</summary>
    public int? Weight { get; set; }
}

/// <summary>A timetable version (FR-044, D-30).</summary>
public class TimetableVersion
{
    public Guid Id { get; set; }
    public int TermId { get; set; }
    public string Name { get; set; } = "";
    public VersionStatus Status { get; set; } = VersionStatus.Draft;
    public VersionOrigin Origin { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>The optimisation run that produced this version (CP-SAT / GA); its wall time is A6 (NFR-002).</summary>
    public Guid? RunId { get; set; }
    public Run? Run { get; set; }
    /// <summary>The version this one was copied from with "copy as Manual draft" (D-50, D-27); null otherwise.</summary>
    public Guid? CopiedFromVersionId { get; set; }
    public List<Assignment> Assignments { get; set; } = [];
}

/// <summary>One status change of a version: from, to, who, when and the comment (D-51, FR-044, FR-059). Never edited or deleted.</summary>
public class VersionStatusChange
{
    public long Id { get; set; }
    public Guid VersionId { get; set; }
    public VersionStatus From { get; set; }
    public VersionStatus To { get; set; }
    /// <summary>User name of the account that made the change.</summary>
    public string ChangedBy { get; set; } = "";
    public DateTimeOffset ChangedAt { get; set; }
    /// <summary>Always present when the Dean returns a version (D-51); optional for the other changes.</summary>
    public string? Comment { get; set; }
}

/// <summary>Time, hall and instructor of one section in one version, with locks (HC-014, FR-035).</summary>
public class Assignment
{
    public long Id { get; set; }
    public Guid VersionId { get; set; }
    public int SectionId { get; set; }
    public Section? Section { get; set; }
    public int DayPatternId { get; set; }
    /// <summary>First slot (1–6); 3-hour blocks also use the next slot.</summary>
    public int StartSlot { get; set; }
    /// <summary>Slot of the Bootcamp 1-hour session (HC-027); null for every other section.</summary>
    public int? SessionSlot { get; set; }
    /// <summary>Null for online sections (HC-028) and placeholders without an assigned hall (HC-029).</summary>
    public int? HallId { get; set; }
    /// <summary>Null = unassigned (FR-058), or a placeholder, which never has one (HC-029).</summary>
    public int? InstructorId { get; set; }
    public bool LockTime { get; set; }
    public bool LockHall { get; set; }
    public bool LockInstructor { get; set; }
}
