namespace Timetabling.Domain.Entities;

/// <summary>A teaching hall (spec §13.0, D-18). All 12 halls are SCI-only.</summary>
public class Hall
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public int Capacity { get; set; }
    /// <summary>Hall has computers; number of PCs equals capacity (D-18).</summary>
    public bool HasComputers { get; set; }
    /// <summary>Special equipment, e.g. "IoT" (HC-022).</summary>
    public string? Equipment { get; set; }
    /// <summary>Building, free text; null = not given (FR-014, D-83).</summary>
    public string? Building { get; set; }
    public bool IsActive { get; set; } = true;
    public List<HallAlias> Aliases { get; set; } = [];
}

public class HallAlias
{
    public int Id { get; set; }
    public int HallId { get; set; }
    public string Alias { get; set; } = "";
}
