using Timetabling.Solver.Model;

namespace Timetabling.Solver.Evaluation;

public enum RuleKind { Hard = 1, Soft = 2 }

/// <summary>
/// One broken rule (NFR-014): the rule ID, what is involved and a readable message. For soft rules
/// <see cref="Units"/> × weight is the penalty; <see cref="Weight"/> overrides the template weight for this one
/// violation (SC-003 priority swap, D-47).
/// </summary>
public sealed record Violation(
    string RuleId, string Message, IReadOnlyList<int> SectionIds, int? InstructorId = null, int? HallId = null, int Units = 1,
    int? Weight = null);

/// <summary>A rule of spec §10 (HC) or §11 (SC). Implemented once here; CP-SAT and the GA must agree with it.</summary>
public interface IRule
{
    string Id { get; }
    RuleKind Kind { get; }
    IEnumerable<Violation> Check(EvaluationContext ctx);
}

public sealed record SoftScore(string RuleId, int Weight, int Units, long Penalty);

public sealed record EvaluationResult(
    IReadOnlyList<Violation> HardViolations,
    IReadOnlyList<Violation> SoftViolations,
    IReadOnlyList<SoftScore> SoftScores,
    IReadOnlyList<int> UnassignedSectionIds)
{
    public bool IsFeasible => HardViolations.Count == 0;
    public long SoftPenalty => SoftScores.Sum(s => s.Penalty);
}

/// <summary>
/// The shared evaluator (NFR-006): the single referee for manual edits, CP-SAT and the GA. Hard rules are always
/// checked; soft rules use the enabled flag and weight of the term's template (FR-054, D-26).
/// Sections without an instructor are reported (FR-058, A5), not counted as violations. A placeholder is never
/// unassigned: another school teaches it (HC-029).
/// </summary>
public sealed class Evaluator(IReadOnlyList<IRule> rules)
{
    public static Evaluator Default() => new(Rules.All);

    public EvaluationResult Evaluate(ProblemInstance instance, Timetable timetable)
    {
        var ctx = new EvaluationContext(instance, timetable);
        var hard = new List<Violation>();
        var soft = new List<Violation>();
        var scores = new List<SoftScore>();

        foreach (var rule in rules)
        {
            if (rule.Kind == RuleKind.Hard)
            {
                hard.AddRange(rule.Check(ctx));
                continue;
            }
            if (!instance.Rules.TryGetValue(rule.Id, out var cfg) || !cfg.Enabled || cfg.Weight is not { } weight) continue;
            var found = rule.Check(ctx).ToList();
            soft.AddRange(found);
            var units = found.Sum(v => v.Units);
            scores.Add(new SoftScore(rule.Id, weight, units, found.Sum(v => (long)v.Units * (v.Weight ?? weight))));
        }

        var unassigned = ctx.Items.Where(i => i.Placement.InstructorId is null && !i.Course.IsPlaceholder).Select(i => i.Section.Id).ToList();
        return new EvaluationResult(hard, soft, scores, unassigned);
    }
}

/// <summary>
/// One placement joined with its section, course, pattern, hall and instructor. <c>Instructor</c> is always null for a
/// placeholder, so it never counts in a load or a preference; HC-029 reports an instructor that was set anyway.
/// </summary>
public sealed record Item(Placement Placement, SectionInfo Section, CourseInfo Course, PatternInfo? Pattern, HallInfo? Hall, InstructorInfo? Instructor)
{
    public int FirstSlot => Placement.StartSlot;
    public int LastSlot => Placement.StartSlot + Course.MeetingSlots - 1;
    public string Name => $"{Course.Label} {Section.Number}";

    /// <summary>
    /// Same weekday and intersecting slots (a 3-hour block covers two slots, HC-013), or a Bootcamp session at the time of
    /// the other section (HC-027).
    /// </summary>
    public bool Overlaps(Item other) =>
        Pattern is not null && other.Pattern is not null
        && ((Pattern.Days & other.Pattern.Days) != 0 && FirstSlot <= other.LastSlot && other.FirstSlot <= LastSlot
            || SessionMeets(other) || other.SessionMeets(this)
            || (Pattern.SessionDay & other.Pattern.SessionDay) != 0 && Placement.SessionSlot is { } s && s == other.Placement.SessionSlot);

    /// <summary>This section's session falls in a meeting of the other one.</summary>
    private bool SessionMeets(Item other) =>
        Placement.SessionSlot is { } s && (Pattern!.SessionDay & other.Pattern!.Days) != 0 && other.FirstSlot <= s && s <= other.LastSlot;
}

/// <summary>Lookups shared by all rules for one evaluation.</summary>
public sealed class EvaluationContext
{
    public ProblemInstance Instance { get; }
    public IReadOnlyList<Item> Items { get; }
    public IReadOnlyDictionary<int, SectionInfo> Sections { get; }
    public IReadOnlyDictionary<int, CourseInfo> Courses { get; }
    public IReadOnlyDictionary<int, InstructorInfo> Instructors { get; }

    public EvaluationContext(ProblemInstance instance, Timetable timetable)
    {
        Instance = instance;
        Sections = instance.Sections.ToDictionary(s => s.Id);
        Courses = instance.Courses.ToDictionary(c => c.Id);
        Instructors = instance.Instructors.ToDictionary(i => i.Id);
        var patterns = instance.Patterns.ToDictionary(p => p.Id);
        var halls = instance.Halls.ToDictionary(h => h.Id);
        Items = timetable.Placements
            .Where(p => Sections.ContainsKey(p.SectionId))
            .Select(p =>
            {
                var s = Sections[p.SectionId];
                var c = Courses[s.CourseId];
                return new Item(p, s, c, patterns.GetValueOrDefault(p.PatternId),
                    p.HallId is { } h ? halls.GetValueOrDefault(h) : null,
                    p.InstructorId is { } i && !c.IsPlaceholder ? Instructors.GetValueOrDefault(i) : null);
            })
            .ToList();
    }

    /// <summary>Sections per instructor who teaches any, by instructor ID (SC-011, SC-022); also the loads the assistant explains (FR-045).</summary>
    public IReadOnlyDictionary<int, int> SectionLoads() => Items.Where(i => i.Instructor is not null).GroupBy(i => i.Instructor!.Id)
        .ToDictionary(g => g.Key, g => g.Select(i => i.Section.Id).Distinct().Count());
}
