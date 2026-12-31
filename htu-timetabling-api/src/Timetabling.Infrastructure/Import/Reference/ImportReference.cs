using System.Text.Json;
using System.Text.Json.Serialization;
using Timetabling.Domain;

namespace Timetabling.Infrastructure.Import.Reference;

/// <summary>
/// The importer's reference data (embedded <c>import-reference.json</c>): course groups (D-13, D-14, D-19, D-39, D-40),
/// label and name aliases (D-37), form title maps, study-plan courses (D-12) and admin-allowed courses (D-41).
/// The file holds instructor names, so it is private; without it the build embeds <c>import-reference.sample.json</c>.
/// </summary>
public sealed record ImportReference(
    List<CourseGroupRef> CourseGroups,
    Dictionary<string, string> LabelAliases,
    Dictionary<string, string?> FormCourseTitles,
    Dictionary<string, List<string>> FormSpecialTopics,
    Dictionary<string, string> InstructorNameAliases,
    Dictionary<string, string> FormNameToInstructor,
    List<PlanCourseRef> PlanCourses,
    Dictionary<string, List<string>> AllowedByAdmin,
    Dictionary<string, Rank> InitialRanks)
{
    private const string ResourceName = "Timetabling.Infrastructure.import-reference.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static ImportReference Load()
    {
        using var stream = typeof(ImportReference).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource {ResourceName} not found.");
        return JsonSerializer.Deserialize<ImportReference>(stream, Json)
            ?? throw new InvalidOperationException("import-reference.json is empty.");
    }

    /// <summary>Workbook label → canonical course-group label (D-37), e.g. "Foc" → "FoC".</summary>
    public string CanonicalLabel(string label) => LabelAliases.GetValueOrDefault(label, label);

    /// <summary>
    /// Canonical instructor name from a workbook cell, or null for an empty or unassigned cell: blank,
    /// "Please Select" and the placeholders X1…X4 (FR-058). Applies the confirmed aliases (D-37).
    /// </summary>
    public string? CanonicalInstructor(string? raw)
    {
        if (raw is null) return null;
        var n = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (n.Length == 0 || n == "Please Select" || IsPlaceholder(n)) return null;
        return InstructorNameAliases.GetValueOrDefault(n, n);
    }

    private static bool IsPlaceholder(string n) => n.Length >= 2 && n[0] == 'X' && n.Skip(1).All(char.IsDigit);
}

public sealed record CourseGroupRef(
    string Label,
    string Title,
    List<string> Codes,
    PearsonLevel Pearson,
    bool NeedsComputers,
    List<string> FixedHalls,
    bool Online,
    int MeetingSlots);

public sealed record PlanCourseRef(string Code, bool Elective, string Label, int Plan, StudyProgram Program, string Semester)
{
    /// <summary>Year level from a semester such as "Y3-S1".</summary>
    public int YearLevel => Semester.Length >= 2 && Semester[0] == 'Y' && char.IsDigit(Semester[1])
        ? Semester[1] - '0'
        : throw new FormatException($"Semester '{Semester}' has no year level.");
}
