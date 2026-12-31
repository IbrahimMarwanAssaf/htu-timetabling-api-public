namespace Timetabling.Domain.Entities;

/// <summary>What the administrator removed on a screen (D-52).</summary>
public enum RemovedItemKind { CourseCode = 1, FixedHall = 2, EligibleCourse = 3, PlaceholderOffering = 4, PlanCourse = 5 }

/// <summary>
/// An item the administrator removed on a management screen: a course code, a fixed hall or a course an
/// instructor was eligible for, whatever its source (D-52, D-55), a placeholder no longer offered in a term (FR-056), or a course of a study plan (D-83, FR-016; <see cref="Code"/> holds plan, program and semester). Re-import skips it and reports "skipped: removed by administrator"; adding the item back on a screen
/// deletes the record. Exactly one of <see cref="Code"/>, <see cref="HallId"/> or <see cref="InstructorId"/> (with
/// <see cref="TermId"/>; for a placeholder <see cref="TermId"/> alone) is set, depending on <see cref="Kind"/>.
/// </summary>
public class RemovedImportItem
{
    public int Id { get; set; }
    public RemovedItemKind Kind { get; set; }
    public int CourseGroupId { get; set; }
    public string? Code { get; set; }
    public int? HallId { get; set; }
    public int? InstructorId { get; set; }
    public int? TermId { get; set; }
    /// <summary>The term in which the course was removed, when a new term took the removal over (D-55, D-61).</summary>
    public int? CarriedFromTermId { get; set; }
    /// <summary>The instructor's form for this term ticks the removed course: shown to the administrator, not added (D-55).</summary>
    public bool TickedInForm { get; set; }
    /// <summary>User name of the administrator; null before local login existed.</summary>
    public string? RemovedBy { get; set; }
    public DateTimeOffset RemovedAt { get; set; }
}

/// <summary>
/// One choice of the administrator on the Instructors screen: a course removed from an instructor, or added (D-61).
/// Choices are only added, never changed: the latest one by <see cref="MadeAt"/>, whichever term it was made in,
/// decides what a new term starts with. Terms that already exist don't change.
/// </summary>
public class EligibilityChoice
{
    public int Id { get; set; }
    public int InstructorId { get; set; }
    public int CourseGroupId { get; set; }
    /// <summary>The term in which the choice was made.</summary>
    public int TermId { get; set; }
    /// <summary>True = added or allowed; false = removed.</summary>
    public bool Allowed { get; set; }
    /// <summary>User name of the administrator.</summary>
    public string? MadeBy { get; set; }
    public DateTimeOffset MadeAt { get; set; }
}
