namespace Timetabling.Domain.Entities;

/// <summary>
/// Maximum students per section by Pearson level (D-20, HC-011, FR-018); one row. Every course keeps the limit that applies
/// to it in <see cref="CourseGroup.SectionLimit"/>, which the settings screen updates together with this row.
/// </summary>
public class SectionLimitSetting
{
    public const int OnlyId = 1;
    public int Id { get; set; } = OnlyId;
    /// <summary>Pearson (HNC/HND) courses.</summary>
    public int Pearson { get; set; }
    /// <summary>All other courses.</summary>
    public int Other { get; set; }

    public int For(PearsonLevel level) => level == PearsonLevel.None ? Other : Pearson;
}

/// <summary>Display name of one of the three programs (FR-010). Adding a program is future work (D-83).</summary>
public class ProgramName
{
    public StudyProgram Program { get; set; }
    public string Name { get; set; } = "";
}
