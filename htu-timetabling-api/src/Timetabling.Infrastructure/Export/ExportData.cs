using Timetabling.Domain;
using Timetabling.Solver.Evaluation;

namespace Timetabling.Infrastructure.Export;

/// <summary>
/// Everything the timetable workbook shows (FR-047, RPT-013), read from the database by <see cref="TimetableExporter"/>.
/// Kept apart from the database so <see cref="TimetableWorkbook"/> can be tested with hand-built data.
/// </summary>
public sealed record ExportData(
    string TermName,
    string VersionName,
    VersionOrigin Origin,
    VersionStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExportedAt,
    // Slot times in slot order: element 0 is slot 1 (D-03).
    IReadOnlyList<(TimeOnly Start, TimeOnly End)> Slots,
    // Day-pattern codes in block order, e.g. SUN/WED, MON/THU, SAT/TUE (D-04).
    IReadOnlyList<string> Patterns,
    // Hall codes in row order (D-18).
    IReadOnlyList<string> Halls,
    IReadOnlyList<ExportRow> Rows,
    IReadOnlyList<ExportProgramRow> Programs,
    ExportEvaluation? Evaluation);

/// <summary>One section of the version with its time, hall, instructor and locks (HC-014, FR-035).</summary>
public sealed record ExportRow(
    int SectionId,
    string Label,
    string Title,
    string Codes,
    int Section,
    string Pattern,
    int StartSlot,
    // Slots per meeting: 2 = 3-hour block (D-39, HC-013).
    int Length,
    // Null = no hall (online, HC-028).
    string? Hall,
    // Null = unassigned (FR-058).
    string? Instructor,
    Rank? Rank,
    bool LockTime,
    bool LockHall,
    bool LockInstructor,
    // Source cell of an imported section (DATA-003).
    string? Source)
{
    /// <summary>Taught by another school (HC-029): no SCI instructor, and not an unassigned section.</summary>
    public bool IsPlaceholder { get; init; }
    /// <summary>An online course (HC-028): the reduced download says "Online" instead of "No hall".</summary>
    public bool IsOnline { get; init; }
    /// <summary>The Bootcamp session (HC-027); null for every other section.</summary>
    public ExportSession? Session { get; init; }
}

/// <summary>
/// A Bootcamp session and where sheet Main shows it: the 3-hour blocks in the block of their day pair
/// (<c>BlockPatterns</c>), the session in the block of the pair that has its day (<c>SessionPattern</c>).
/// </summary>
public sealed record ExportSession(string Day, int Slot, IReadOnlyList<ExportBlock> BlockPatterns, string SessionPattern);

/// <summary>
/// A block of sheet Main with 3-hour blocks of a Bootcamp. <c>Days</c> is set when the block has other days than the
/// Bootcamp, as in Summer, where MON and THU are in different patterns (HC-027, D-65).
/// </summary>
public sealed record ExportBlock(string Pattern, string? Days);

/// <summary>A clash group (program × plan × year level, D-15, D-44) and one of its sections, for the program view of FR-047.</summary>
public sealed record ExportProgramRow(string Group, StudyProgram Program, PlanVersion Plan, int YearLevel, int SectionId);

/// <summary>The shared evaluator's result (NFR-006, RPT-001, RPT-002, RPT-007) and the names to print it with.</summary>
public sealed record ExportEvaluation(
    string TemplateName,
    EvaluationResult Result,
    IReadOnlyDictionary<int, string> SectionNames,
    IReadOnlyDictionary<int, string> InstructorNames,
    IReadOnlyDictionary<int, string> HallNames);
