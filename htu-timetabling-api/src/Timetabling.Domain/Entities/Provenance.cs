namespace Timetabling.Domain.Entities;

/// <summary>Where an imported record came from (DATA-003).</summary>
public sealed class Provenance
{
    public string SourceFile { get; set; } = "";
    public string? SourceSheet { get; set; }
    public string? SourceCell { get; set; }
    public DateTimeOffset ImportedAt { get; set; }
}
