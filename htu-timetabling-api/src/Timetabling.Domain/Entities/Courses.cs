namespace Timetabling.Domain.Entities;

/// <summary>
/// One course as scheduled: all codes with the same title form one group, and one section serves
/// every code and counts once for load (D-13, FR-052).
/// </summary>
public class CourseGroup
{
    public int Id { get; set; }
    /// <summary>Short label used in the workbooks, e.g. "FoC", "Adv. Prog.".</summary>
    public string Label { get; set; } = "";
    public string Title { get; set; } = "";
    public PearsonLevel Pearson { get; set; }
    /// <summary>Maximum students per section: the stored limit of its Pearson level, at first 22 Pearson and 24 otherwise (D-20, <see cref="SectionLimitSetting"/>).</summary>
    public int SectionLimit { get; set; }
    /// <summary>Must be held in a computer hall (D-19, D-40, HC-023).</summary>
    public bool NeedsComputers { get; set; }
    /// <summary>Online: fixed time, no hall (D-07, HC-028).</summary>
    public bool IsOnline { get; set; }
    /// <summary>Slots per meeting: 1 = 90 min, 2 = 3-hour block (D-39, HC-013).</summary>
    public int MeetingSlots { get; set; } = 1;
    /// <summary>Not timetabled (D-08): no slot, hall or load.</summary>
    public bool IsTimetabled { get; set; } = true;
    /// <summary>
    /// Taught by another school: it blocks its clash groups, but has no SCI instructor and a hall only if one is assigned
    /// (HC-029, D-09, FR-056). Entered with the placeholder file, not by the importer (D-43).
    /// </summary>
    public bool IsPlaceholder { get; set; }
    /// <summary>Two 3-hour blocks and one 1-hour session in one of the two Bootcamp patterns (HC-027, D-06); placeholders only.</summary>
    public bool IsBootcamp { get; set; }
    public List<CourseCode> Codes { get; set; } = [];
    /// <summary>If not empty, the course may only use these halls (HC-021, HC-022).</summary>
    public List<Hall> FixedHalls { get; set; } = [];
}

/// <summary>A catalogue code belonging to a course group.</summary>
public class CourseCode
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public int CourseGroupId { get; set; }
}

/// <summary>A course in a study plan (Appendix C/D).</summary>
public class PlanCourse
{
    public int Id { get; set; }
    public PlanVersion Plan { get; set; }
    public StudyProgram Program { get; set; }
    public int YearLevel { get; set; }
    /// <summary>"Y2-S1", "Summer", …</summary>
    public string Semester { get; set; } = "";
    public bool IsElective { get; set; }
    public int CourseGroupId { get; set; }
}

/// <summary>
/// Student clash group: program × plan version × year level, both semesters (D-15, D-44). Its courses must admit at least one
/// clash-free choice of sections (HC-024, HC-030).
/// </summary>
public class ClashGroup
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public StudyProgram Program { get; set; }
    public PlanVersion Plan { get; set; }
    public int YearLevel { get; set; }
    /// <summary>
    /// Entered by the administrator (FR-016). False = generated from the study plans: rebuilt when a plan changes and on
    /// re-import, and never edited directly.
    /// </summary>
    public bool IsManual { get; set; }
    public List<CourseGroup> Courses { get; set; } = [];
}
