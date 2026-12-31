using Timetabling.Solver.Model;

namespace Timetabling.Solver.Evaluation;

/// <summary>Number of changes against a starting version, split by part (SC-013, D-59).</summary>
public sealed record ChangeCounts(int Time, int Hall, int Instructor)
{
    public int Total => Time + Hall + Instructor;

    /// <summary>
    /// Changes of <paramref name="now"/> against <paramref name="start"/>. Sections that are in only one of the two are
    /// not counted: they have nothing to be compared with. Nor are the halls of <paramref name="onlineSectionIds"/>: the
    /// hall of an online section is ignored (D-68).
    /// </summary>
    public static ChangeCounts Between(Timetable start, Timetable now, IReadOnlySet<int> onlineSectionIds)
    {
        var from = start.Placements.ToDictionary(p => p.SectionId);
        var pairs = now.Placements.Where(p => from.ContainsKey(p.SectionId)).Select(p => (From: from[p.SectionId], To: p)).ToList();
        return new ChangeCounts(
            pairs.Count(p => MinimalChange.TimeChanged(p.From, p.To.PatternId, p.To.StartSlot, p.To.SessionSlot)),
            pairs.Count(p => MinimalChange.HallChanged(p.From, p.To.HallId, onlineSectionIds.Contains(p.To.SectionId))),
            pairs.Count(p => MinimalChange.InstructorChanged(p.From, p.To.InstructorId)));
    }
}

/// <summary>
/// SC-013 (D-59, FR-034): one unit per changed time, hall or instructor against the version a re-optimisation started
/// from. The three tests below are the only definition of a change; CP-SAT builds its cost terms from them too.
/// </summary>
public sealed class MinimalChange : IRule
{
    public const string RuleId = "SC-013";

    /// <summary>D-59: 500 per change unless the run says otherwise.</summary>
    public const int DefaultWeight = 500;

    /// <summary>
    /// Technical limit, not an HTU rule: with three changes for each of about 150 sections, all changes together stay
    /// below the GA's cost of one hard violation, so keeping a section never pays for breaking a hard rule.
    /// </summary>
    public const int MaxWeight = 10_000;

    public string Id => RuleId;
    public RuleKind Kind => RuleKind.Soft;

    /// <summary>Day pair and slot together are one change, with the Bootcamp session slot where there is one (HC-027).</summary>
    public static bool TimeChanged(Placement start, int patternId, int startSlot, int? sessionSlot = null) =>
        start.PatternId != patternId || start.StartSlot != startSlot || start.SessionSlot != sessionSlot;

    /// <summary>
    /// Filling an empty hall is free; another hall, or none where there was one, is a change. Online sections never have a
    /// hall change: their hall is ignored (D-68), and losing it can't be avoided.
    /// </summary>
    public static bool HallChanged(Placement start, int? hallId, bool online) => !online && start.HallId is { } h && h != hallId;

    /// <summary>Filling an empty instructor is free; another instructor, or none where there was one, is a change.</summary>
    public static bool InstructorChanged(Placement start, int? instructorId) => start.InstructorId is { } i && i != instructorId;

    public IEnumerable<Violation> Check(EvaluationContext ctx)
    {
        if (ctx.Instance.StartingVersion is not { } start) yield break;
        foreach (var i in ctx.Items)
        {
            if (!start.TryGetValue(i.Section.Id, out var s)) continue;   // a section added after the starting version
            var p = i.Placement;
            if (TimeChanged(s, p.PatternId, p.StartSlot, p.SessionSlot))
                yield return new Violation(Id, $"{i.Name}: time changed from the starting version", [i.Section.Id]);
            if (HallChanged(s, p.HallId, i.Course.IsOnline))
                yield return new Violation(Id, $"{i.Name}: hall changed from the starting version", [i.Section.Id], HallId: p.HallId);
            if (InstructorChanged(s, p.InstructorId))
                yield return new Violation(Id, $"{i.Name}: instructor changed from the starting version", [i.Section.Id], InstructorId: p.InstructorId);
        }
    }
}
