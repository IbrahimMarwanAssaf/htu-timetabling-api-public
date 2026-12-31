using System.Text.Json;
using System.Text.Json.Serialization;
using Timetabling.Domain;

namespace Timetabling.Infrastructure.Import.Placeholders;

/// <summary>Who decides the time of a placeholder (D-09): (a) agreed with the other school, or (b) proposed by the system.</summary>
public enum PlaceholderMode { Agreed = 1, Proposed = 2 }

/// <summary>
/// The placeholder file (HC-029, FR-056, D-43): the administrator fills it in, <see cref="PlaceholderImporter"/> reads it.
/// Documented in <c>docs/placeholders.md</c>.
/// </summary>
public sealed record PlaceholderFile(
    [property: JsonRequired] bool SampleData,
    [property: JsonRequired] List<PlaceholderCourse> Placeholders)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,   // a misspelt field is an error, not silently ignored
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <exception cref="JsonException">The text is not a valid placeholder file; the message names the place.</exception>
    public static PlaceholderFile Parse(string json) =>
        JsonSerializer.Deserialize<PlaceholderFile>(json, Options) ?? throw new JsonException("The file is empty.");
}

/// <summary>One course of another school. <c>MeetingSlots</c>: 1 = 90 minutes, 2 = 3-hour block; Bootcamp is always 2 (D-06).</summary>
public sealed record PlaceholderCourse(
    [property: JsonRequired] string Label,
    [property: JsonRequired] string Title,
    [property: JsonRequired] PlaceholderMode Mode,
    [property: JsonRequired] int MeetingSlots,
    [property: JsonRequired] List<PlaceholderGroup> Groups,
    [property: JsonRequired] List<PlaceholderSection> Sections)
{
    public List<string> Codes { get; init; } = [];
    public bool Bootcamp { get; init; }
}

/// <summary>A student clash group: program × plan version × year level (D-15).</summary>
public sealed record PlaceholderGroup(
    [property: JsonRequired] StudyProgram Program, [property: JsonRequired] int Plan, [property: JsonRequired] int YearLevel);

/// <summary><c>Size</c>: expected students, null = unknown. <c>Hall</c>: an SCI hall assigned by the administrator, null = none.</summary>
public sealed record PlaceholderSection([property: JsonRequired] int Number)
{
    public int? Size { get; init; }
    public string? Hall { get; init; }
    public PlaceholderTime? Agreed { get; init; }
}

/// <summary>An agreed time: day-pattern code, first slot and, for Bootcamp, the slot of the 1-hour session (HC-027).</summary>
public sealed record PlaceholderTime([property: JsonRequired] string Days, [property: JsonRequired] int Slot)
{
    public int? SessionSlot { get; init; }
}
