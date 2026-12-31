namespace Timetabling.Domain.Entities;

/// <summary>A term (D-01). Name example: "Fall 2026/27".</summary>
public class Term
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public TermKind Kind { get; set; }
    /// <summary>Starting year of the academic year, e.g. 2026 for 2026/27 (D-38).</summary>
    public int AcademicYearStart { get; set; }
    /// <summary>Until when instructors may answer the preference form (FR-048, D-29); null = the form is closed.</summary>
    public DateTimeOffset? PreferenceDeadline { get; set; }

    /// <summary>True until the deadline has passed (D-29).</summary>
    public bool PreferenceFormIsOpen(DateTimeOffset now) => PreferenceDeadline is { } deadline && now <= deadline;
}

/// <summary>
/// One of six slots, at first 90 minutes each from 08:30 to 17:30 with slot 6 as the overflow slot (D-03, SC-014). The
/// administrator can change the times and which slot is the overflow slot (FR-015); there are always six.
/// </summary>
public class TimeSlot
{
    public int Index { get; set; }
    public TimeOnly Start { get; set; }
    public TimeOnly End { get; set; }
    public bool IsOverflow { get; set; }
}

/// <summary>Weekdays on which a section meets in the same slot (D-04, HC-012).</summary>
public class DayPattern
{
    public int Id { get; set; }
    /// <summary>Code as written in the workbooks, e.g. "SUN/WED".</summary>
    public string Code { get; set; } = "";
    public TeachingDays Days { get; set; }
    /// <summary>The day of the Bootcamp 1-hour session, in the two Bootcamp patterns only (HC-027, D-06); None otherwise.</summary>
    public TeachingDays SessionDay { get; set; }
    /// <summary>Term kinds in which this pattern may be used.</summary>
    public bool ForFallSpring { get; set; }
    public bool ForSummer { get; set; }
}
