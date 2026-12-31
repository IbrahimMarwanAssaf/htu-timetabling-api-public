using Timetabling.Domain;
using Timetabling.Solver.Model;

namespace Timetabling.Solver.Evaluation;

/// <summary>
/// The rules of spec v1.1 §10/§11 that the evaluator checks. HC-014 compares with the instance's locks (from a base
/// version) and with times agreed with other schools, SC-013 with its starting version (only when re-optimising, D-59).
/// Placeholders (HC-029) take part in the hard rules and, of the soft goals, only in SC-013, SC-018, SC-019 and, with a
/// proposed time, SC-014 (D-65). Soft penalty units follow D-47. SC-021 is off for the deadline (D-47). SC-015 is always met: a placement has one hall for both meetings.
/// </summary>
public static class Rules
{
    public static readonly IReadOnlyList<IRule> All =
    [
        new InstructorClash(), new HallClash(), new HallCapacity(), new Unavailability(), new EveryScheduledOnce(),
        new Eligibility(), new RankLimits(), new SectionLimit(), new AllowedPatternAndSlots(), new FixedHalls(),
        new ComputerHalls(), new StudentClash(), new LockedValues(), new BootcampPattern(), new HallNeeded(), new PlaceholderEvents(),
        new PreferredSlots(), new AvoidSaturday(), new TickedCourse(), new HallFit(), new AvoidOverflow(), new MinimumLoad(),
        new BalancedLoads(), new GraduatingStudents(), new TwoDayPairs(), new SpreadAcrossInstructors(), new OnlineLastSlot(),
        new MinimalChange(),
    ];

    /// <summary>
    /// SC-003 (D-47): for an instructor whose priority is 'Course', SC-001 and SC-004 swap weights. Returns the weight
    /// to use for this instructor's violation of <paramref name="ruleId"/>, or null for the template weight. The other
    /// goal's weight counts also when the template switches that goal off; CP-SAT uses this method too.
    /// </summary>
    internal static int? PriorityWeight(ProblemInstance instance, InstructorInfo instructor, string ruleId)
    {
        if (instructor.Preference?.Priority != PreferencePriority.Course) return null;
        var other = ruleId == "SC-001" ? "SC-004" : "SC-001";
        return instance.Rules.TryGetValue(other, out var c) ? c.Weight : null;
    }

    internal static IEnumerable<(Item A, Item B)> OverlappingPairs(IEnumerable<IGrouping<int, Item>> groups) =>
        from g in groups
        let list = g.ToList()
        from i in Enumerable.Range(0, list.Count)
        from j in Enumerable.Range(i + 1, list.Count - i - 1)
        where list[i].Overlaps(list[j])
        select (list[i], list[j]);

    internal static IEnumerable<TeachingDays> Days(TeachingDays d) =>
        Enum.GetValues<TeachingDays>().Where(x => x != TeachingDays.None && d.HasFlag(x));
}

/// <summary>HC-001: an instructor is never in two places at once.</summary>
public sealed class InstructorClash : IRule
{
    public string Id => "HC-001";
    public RuleKind Kind => RuleKind.Hard;
    public IEnumerable<Violation> Check(EvaluationContext ctx) =>
        Rules.OverlappingPairs(ctx.Items.Where(i => i.Instructor is not null).GroupBy(i => i.Instructor!.Id))
            .Select(p => new Violation(Id, $"{p.A.Instructor!.Name} teaches {p.A.Name} and {p.B.Name} at the same time",
                [p.A.Section.Id, p.B.Section.Id], InstructorId: p.A.Instructor.Id));
}

/// <summary>HC-002: a hall hosts one section at a time. Online sections use no hall (HC-028).</summary>
public sealed class HallClash : IRule
{
    public string Id => "HC-002";
    public RuleKind Kind => RuleKind.Hard;
    public IEnumerable<Violation> Check(EvaluationContext ctx) =>
        Rules.OverlappingPairs(ctx.Items.Where(i => i.Hall is not null && !i.Course.IsOnline).GroupBy(i => i.Hall!.Id))
            .Select(p => new Violation(Id, $"{p.A.Name} and {p.B.Name} share {p.A.Hall!.Code} at the same time",
                [p.A.Section.Id, p.B.Section.Id], HallId: p.A.Hall.Id));
}

/// <summary>HC-004: section size ≤ hall capacity (§13.0).</summary>
public sealed class HallCapacity : IRule
{
    public string Id => "HC-004";
    public RuleKind Kind => RuleKind.Hard;
    public IEnumerable<Violation> Check(EvaluationContext ctx) =>
        ctx.Items.Where(i => i.Hall is not null && !i.Course.IsOnline && i.Section.Size > i.Hall.Capacity)
            .Select(i => new Violation(Id, $"{i.Name}: {i.Section.Size} students in {i.Hall!.Code} ({i.Hall.Capacity} seats)",
                [i.Section.Id], HallId: i.Hall.Id));
}

/// <summary>HC-006: no section when its instructor is unavailable (approved unavailability, D-25).</summary>
public sealed class Unavailability : IRule
{
    public string Id => "HC-006";
    public RuleKind Kind => RuleKind.Hard;
    public IEnumerable<Violation> Check(EvaluationContext ctx) =>
        from i in ctx.Items
        where i.Instructor is { Unavailable.Count: > 0 } && i.Pattern is not null
        where Rules.Days(i.Pattern!.Days).Any(d => Enumerable.Range(i.FirstSlot, i.Course.MeetingSlots)
            .Any(s => i.Instructor!.Unavailable.Contains((d, s))))
        select new Violation(Id, $"{i.Instructor!.Name} is unavailable for {i.Name}", [i.Section.Id], InstructorId: i.Instructor.Id);
}

/// <summary>HC-008: every offered section is scheduled exactly once.</summary>
public sealed class EveryScheduledOnce : IRule
{
    public string Id => "HC-008";
    public RuleKind Kind => RuleKind.Hard;
    public IEnumerable<Violation> Check(EvaluationContext ctx)
    {
        var counts = ctx.Items.GroupBy(i => i.Section.Id).ToDictionary(g => g.Key, g => g.Count());
        foreach (var s in ctx.Instance.Sections)
        {
            var n = counts.GetValueOrDefault(s.Id);
            if (n == 1) continue;
            var name = $"{ctx.Courses[s.CourseId].Label} {s.Number}";
            yield return new Violation(Id, n == 0 ? $"{name} is not scheduled" : $"{name} is scheduled {n} times", [s.Id]);
        }
    }
}

/// <summary>
/// HC-009: an instructor teaches only eligible course groups: ticked, taught before or allowed (D-23). Someone who is
/// deactivated, or not available in Summer (D-22, D-56), is eligible for nothing: they are not in the snapshot, so a
/// version that still names them is reported here instead of being skipped (BR-002, NFR-011).
/// </summary>
public sealed class Eligibility : IRule
{
    public string Id => "HC-009";
    public RuleKind Kind => RuleKind.Hard;
    public IEnumerable<Violation> Check(EvaluationContext ctx) =>
        ctx.Items.Where(i => i.Instructor is not null && !i.Instructor.EligibleCourseIds.Contains(i.Course.Id))
            .Select(i => new Violation(Id, $"{i.Instructor!.Name} is not eligible for {i.Course.Label}", [i.Section.Id],
                InstructorId: i.Instructor.Id))
            .Concat(ctx.Items.Where(i => i is { Instructor: null, Placement.InstructorId: not null, Course.IsPlaceholder: false })
                .Select(i => new Violation(Id, $"{i.Name}: its instructor is deactivated or not available in this term", [i.Section.Id],
                    InstructorId: i.Placement.InstructorId)));
}

/// <summary>HC-010: sections ≤ max sections and distinct course groups ≤ max subjects (§12.4, D-21, overrides FR-055).</summary>
public sealed class RankLimits : IRule
{
    public string Id => "HC-010";
    public RuleKind Kind => RuleKind.Hard;
    public IEnumerable<Violation> Check(EvaluationContext ctx)
    {
        foreach (var g in ctx.Items.Where(i => i.Instructor is not null).GroupBy(i => i.Instructor!))
        {
            int sections = g.Select(i => i.Section.Id).Distinct().Count(), subjects = g.Select(i => i.Course.Id).Distinct().Count();
            if (sections > g.Key.MaxSections || subjects > g.Key.MaxSubjects)
                yield return new Violation(Id,
                    $"{g.Key.Name}: {sections} sections (max {g.Key.MaxSections}), {subjects} subjects (max {g.Key.MaxSubjects})",
                    g.Select(i => i.Section.Id).ToList(), InstructorId: g.Key.Id);
        }
    }
}

/// <summary>HC-011: section size ≤ 22 Pearson / 24 other, plus an approved +1/+2 (D-20). SCI's limits, so not for placeholders.</summary>
public sealed class SectionLimit : IRule
{
    public string Id => "HC-011";
    public RuleKind Kind => RuleKind.Hard;
    public IEnumerable<Violation> Check(EvaluationContext ctx) =>
        ctx.Instance.Sections.Where(s => !ctx.Courses[s.CourseId].IsPlaceholder && s.Size > ctx.Courses[s.CourseId].SectionLimit + s.CapacityOverride)
            .Select(s => new Violation(Id, $"{ctx.Courses[s.CourseId].Label} {s.Number}: {s.Size} students " +
                $"(limit {ctx.Courses[s.CourseId].SectionLimit} + {s.CapacityOverride})", [s.Id]));
}

/// <summary>
/// HC-012, HC-013, HC-020: one allowed day pattern of the term; the whole block inside the six slots. A Bootcamp pattern is
/// not allowed for other courses; which pattern Bootcamp itself uses is HC-027.
/// </summary>
public sealed class AllowedPatternAndSlots : IRule
{
    public string Id => "HC-012";
    public RuleKind Kind => RuleKind.Hard;
    public IEnumerable<Violation> Check(EvaluationContext ctx)
    {
        foreach (var i in ctx.Items)
        {
            if (i.Pattern is not { Allowed: true } || i.Pattern.IsBootcamp && !i.Course.IsBootcamp)
                yield return new Violation(Id, $"{i.Name}: day pattern not allowed in this term", [i.Section.Id]);
            if (i.FirstSlot < 1 || i.LastSlot > ctx.Instance.SlotCount)
                yield return new Violation("HC-013", $"{i.Name}: slots {i.FirstSlot}–{i.LastSlot} outside 1–{ctx.Instance.SlotCount}", [i.Section.Id]);
        }
    }
}

/// <summary>HC-021 (FoC in IJC-01/02) and HC-022 (IoT in S-212/S-214): the course group's fixed halls.</summary>
public sealed class FixedHalls : IRule
{
    public string Id => "HC-021";
    public RuleKind Kind => RuleKind.Hard;
    public IEnumerable<Violation> Check(EvaluationContext ctx) =>
        ctx.Items.Where(i => !i.Course.IsOnline && i.Course.FixedHallIds.Count > 0 && (i.Hall is null || !i.Course.FixedHallIds.Contains(i.Hall.Id)))
            .Select(i => new Violation(i.Course.Label == "IoT" ? "HC-022" : Id,
                $"{i.Name} must use its fixed halls, not {i.Hall?.Code ?? "no hall"}", [i.Section.Id], HallId: i.Hall?.Id));
}

/// <summary>
/// HC-028: only an online section is held without a hall. A hall that is deactivated is not in the snapshot and counts as
/// no hall, so a version that still uses it is reported instead of being skipped (BR-002, NFR-011). The hall of an online
/// section is ignored (D-68); a course with fixed halls is HC-021's case and a placeholder HC-029's.
/// </summary>
public sealed class HallNeeded : IRule
{
    public string Id => "HC-028";
    public RuleKind Kind => RuleKind.Hard;
    public IEnumerable<Violation> Check(EvaluationContext ctx) =>
        ctx.Items.Where(i => i.Hall is null && i.Course is { IsOnline: false, IsPlaceholder: false, FixedHallIds.Count: 0 })
            .Select(i => new Violation(Id, i.Placement.HallId is null ? $"{i.Name} has no hall" : $"{i.Name}: its hall is deactivated",
                [i.Section.Id], HallId: i.Placement.HallId));
}

/// <summary>HC-023 (and HC-005): courses that need computers use a computer hall (D-19, D-40).</summary>
public sealed class ComputerHalls : IRule
{
    public string Id => "HC-023";
    public RuleKind Kind => RuleKind.Hard;
    public IEnumerable<Violation> Check(EvaluationContext ctx) =>
        ctx.Items.Where(i => i.Course.NeedsComputers && !i.Course.IsOnline && i.Hall is { HasComputers: false })
            .Select(i => new Violation(Id, $"{i.Name} needs computers; {i.Hall!.Code} has none", [i.Section.Id], HallId: i.Hall.Id));
}

/// <summary>
/// HC-024 / HC-030 (D-15, D-44): in every active clash group (program × plan × year level), the offered course
/// groups admit at least one choice of one section each with no two overlapping. Online sections count (HC-028).
/// </summary>
public sealed class StudentClash : IRule
{
    public string Id => "HC-024";
    public RuleKind Kind => RuleKind.Hard;

    public IEnumerable<Violation> Check(EvaluationContext ctx)
    {
        var byCourse = ctx.Items.Where(i => i.Pattern is not null).GroupBy(i => i.Course.Id).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var group in ctx.Instance.ClashGroups)
        {
            // Fewest sections first keeps the search small.
            var options = group.CourseIds.Where(byCourse.ContainsKey).Select(c => byCourse[c]).OrderBy(l => l.Count).ToList();
            if (options.Count < 2 || HasClashFreeChoice(options, 0, [])) continue;
            yield return new Violation(Id,
                $"{group.Name}: no clash-free choice of sections for {string.Join(", ", options.Select(o => o[0].Course.Label))}",
                options.SelectMany(o => o.Select(i => i.Section.Id)).ToList());
        }
    }

    public static bool HasClashFreeChoice(IReadOnlyList<List<Item>> options, int k, List<Item> chosen)
    {
        if (k == options.Count) return true;
        foreach (var candidate in options[k])
        {
            if (chosen.Any(c => c.Overlaps(candidate))) continue;
            chosen.Add(candidate);
            if (HasClashFreeChoice(options, k + 1, chosen)) return true;
            chosen.RemoveAt(chosen.Count - 1);
        }
        return false;
    }
}

/// <summary>
/// HC-014 (FR-035, D-27): a locked time, hall or instructor keeps the base version's value. One violation per locked
/// part that differs. A locked section missing from the timetable is HC-008's case. A time agreed with another school is
/// always locked, without any base version (D-09); a placeholder's hall and instructor are HC-029's case.
/// </summary>
public sealed class LockedValues : IRule
{
    public string Id => "HC-014";
    public RuleKind Kind => RuleKind.Hard;
    public IEnumerable<Violation> Check(EvaluationContext ctx)
    {
        foreach (var i in ctx.Items)
        {
            var p = i.Placement;
            var time = new StartOption(p.PatternId, p.StartSlot, p.SessionSlot);
            if (i.Section.AgreedTime is { } agreed)
            {
                if (time != agreed)
                    yield return new Violation(Id, $"{i.Name}: not at the time agreed with the other school", [i.Section.Id]);
                continue;
            }
            if (!ctx.Instance.Locks.TryGetValue(i.Section.Id, out var l)) continue;
            if (l.Time && time != l.StartOption)
                yield return new Violation(Id, $"{i.Name}: locked time changed", [i.Section.Id]);
            if (i.Course.IsPlaceholder) continue;
            if (l.Hall && !i.Course.IsOnline && p.HallId != l.HallId)   // D-68
                yield return new Violation(Id, $"{i.Name}: locked hall changed", [i.Section.Id], HallId: p.HallId);
            if (l.Instructor && p.InstructorId != l.InstructorId)
                yield return new Violation(Id, $"{i.Name}: locked instructor changed", [i.Section.Id], InstructorId: p.InstructorId);
        }
    }
}

/// <summary>
/// HC-027 (D-06): Bootcamp uses SUN+WED blocks with a TUE session or MON+THU blocks with a SAT session, in every term
/// (D-65); the session has its own slot. No other section has a session.
/// </summary>
public sealed class BootcampPattern : IRule
{
    public string Id => "HC-027";
    public RuleKind Kind => RuleKind.Hard;
    public IEnumerable<Violation> Check(EvaluationContext ctx)
    {
        foreach (var i in ctx.Items)
        {
            if (!i.Course.IsBootcamp)
            {
                if (i.Placement.SessionSlot is not null)
                    yield return new Violation(Id, $"{i.Name}: only Bootcamp has a separate 1-hour session", [i.Section.Id]);
                continue;
            }
            if (i.Pattern is { IsBootcamp: false })
                yield return new Violation(Id, $"{i.Name}: {i.Pattern.Code} is not a Bootcamp pattern", [i.Section.Id]);
            if (i.Placement.SessionSlot is not { } s || s < 1 || s > ctx.Instance.SlotCount)
                yield return new Violation(Id, $"{i.Name}: the 1-hour session has no slot from 1 to {ctx.Instance.SlotCount}", [i.Section.Id]);
        }
    }
}

/// <summary>
/// HC-029 (D-09, FR-056): a placeholder has no SCI instructor, and exactly the hall the administrator assigned, or none.
/// That it blocks its clash groups is HC-024.
/// </summary>
public sealed class PlaceholderEvents : IRule
{
    public string Id => "HC-029";
    public RuleKind Kind => RuleKind.Hard;
    public IEnumerable<Violation> Check(EvaluationContext ctx)
    {
        foreach (var i in ctx.Items.Where(i => i.Course.IsPlaceholder))
        {
            if (i.Placement.InstructorId is { } instructor)
                yield return new Violation(Id, $"{i.Name} is taught by another school and has no SCI instructor", [i.Section.Id], InstructorId: instructor);
            if (i.Placement.HallId != i.Section.AssignedHallId)
                yield return new Violation(Id, i.Section.AssignedHallId is null
                    ? $"{i.Name} uses a hall, but none is assigned to it"
                    : $"{i.Name} is not in the hall assigned to it", [i.Section.Id], HallId: i.Placement.HallId);
        }
    }
}

/// <summary>SC-001 (weight 1000): one unit per section whose slots are not all among its instructor's preferred slots.</summary>
public sealed class PreferredSlots : IRule
{
    public string Id => "SC-001";
    public RuleKind Kind => RuleKind.Soft;
    public IEnumerable<Violation> Check(EvaluationContext ctx) =>
        ctx.Items.Where(i => i.Instructor?.Preference is { PreferredSlots.Count: > 0 } p
                             && Enumerable.Range(i.FirstSlot, i.Course.MeetingSlots).Any(s => !p.PreferredSlots.Contains(s)))
            .Select(i => new Violation(Id, $"{i.Name}: slot {i.FirstSlot} is not preferred by {i.Instructor!.Name}", [i.Section.Id],
                InstructorId: i.Instructor.Id, Weight: Rules.PriorityWeight(ctx.Instance, i.Instructor, Id)));
}

/// <summary>SC-002 (weight 100): one unit per Saturday section of an instructor who answered 'No' (D-25).</summary>
public sealed class AvoidSaturday : IRule
{
    public string Id => "SC-002";
    public RuleKind Kind => RuleKind.Soft;
    public IEnumerable<Violation> Check(EvaluationContext ctx) =>
        ctx.Items.Where(i => i.Instructor?.Preference is { OkWithSaturday: false } && i.Pattern is not null
                             && i.Pattern.Days.HasFlag(TeachingDays.Sat))
            .Select(i => new Violation(Id, $"{i.Name} is on Saturday; {i.Instructor!.Name} answered 'No'", [i.Section.Id],
                InstructorId: i.Instructor.Id));
}

/// <summary>SC-004 (weight 500): one unit per section taught by an instructor who did not tick that course.</summary>
public sealed class TickedCourse : IRule
{
    public string Id => "SC-004";
    public RuleKind Kind => RuleKind.Soft;
    public IEnumerable<Violation> Check(EvaluationContext ctx) =>
        ctx.Items.Where(i => i.Instructor is not null && !i.Instructor.TickedCourseIds.Contains(i.Course.Id))
            .Select(i => new Violation(Id, $"{i.Instructor!.Name} did not tick {i.Course.Label}", [i.Section.Id],
                InstructorId: i.Instructor.Id, Weight: Rules.PriorityWeight(ctx.Instance, i.Instructor, Id)));
}

/// <summary>SC-009 (weight 10): one unit per section with more than 10 empty seats (D-47).</summary>
public sealed class HallFit : IRule
{
    public const int MaxEmptySeats = 10;
    public string Id => "SC-009";
    public RuleKind Kind => RuleKind.Soft;
    public IEnumerable<Violation> Check(EvaluationContext ctx) =>
        ctx.Items.Where(i => i.Hall is not null && i.Course is { IsOnline: false, IsPlaceholder: false } && i.Hall.Capacity - i.Section.Size > MaxEmptySeats)
            .Select(i => new Violation(Id, $"{i.Name}: {i.Hall!.Capacity - i.Section.Size} empty seats in {i.Hall.Code}",
                [i.Section.Id], HallId: i.Hall.Id));
}

/// <summary>
/// SC-014 (weight 200): one unit per non-online section that uses the overflow slot, 16:00–17:30 unless changed (FR-015, D-03, D-47, D-66). A placeholder
/// counts only when the system proposes its time, also if that time was locked later; an agreed time never counts (D-65).
/// </summary>
public sealed class AvoidOverflow : IRule
{
    public string Id => "SC-014";
    public RuleKind Kind => RuleKind.Soft;
    public IEnumerable<Violation> Check(EvaluationContext ctx) =>
        ctx.Items.Where(i => Applies(i.Course, i.Section) && UsesOverflow(ctx.Instance, i.FirstSlot, i.LastSlot, i.Placement.SessionSlot))
            .Select(i => new Violation(Id, $"{i.Name} uses the {ctx.Instance.OverflowStart} slot", [i.Section.Id]));

    /// <summary>The sections this goal is about, for the evaluator and CP-SAT alike: online ones are exempt (D-47), agreed times too (D-65).</summary>
    public static bool Applies(CourseInfo course, SectionInfo section) =>
        !course.IsOnline && !(course.IsPlaceholder && section.AgreedTime is not null);

    /// <summary>One unit per section, however many of its slots are in the overflow slot; the Bootcamp session is one of them (D-66).</summary>
    public static bool UsesOverflow(ProblemInstance inst, int firstSlot, int lastSlot, int? sessionSlot) =>
        firstSlot <= inst.OverflowSlot && inst.OverflowSlot <= lastSlot || sessionSlot == inst.OverflowSlot;
}

/// <summary>SC-022 (proposed weight 2000): one unit per section an instructor is below the minimum load.</summary>
public sealed class MinimumLoad : IRule
{
    public string Id => "SC-022";
    public RuleKind Kind => RuleKind.Soft;
    public IEnumerable<Violation> Check(EvaluationContext ctx)
    {
        var load = ctx.SectionLoads();
        foreach (var t in ctx.Instance.Instructors.Where(t => t.MinSections > 0))
        {
            var missing = t.MinSections - load.GetValueOrDefault(t.Id);
            if (missing > 0)
                yield return new Violation(Id, $"{t.Name}: {load.GetValueOrDefault(t.Id)} sections, minimum {t.MinSections}", [],
                    InstructorId: t.Id, Units: missing);
        }
    }
}

/// <summary>SC-011 (weight 60, D-47): per rank, highest minus lowest section count among that rank's instructors.</summary>
public sealed class BalancedLoads : IRule
{
    public string Id => "SC-011";
    public RuleKind Kind => RuleKind.Soft;
    public IEnumerable<Violation> Check(EvaluationContext ctx)
    {
        var load = ctx.SectionLoads();
        foreach (var rank in ctx.Instance.Instructors.GroupBy(t => t.Rank).Where(g => g.Count() > 1))
        {
            var loads = rank.Select(t => load.GetValueOrDefault(t.Id)).ToList();
            var spread = loads.Max() - loads.Min();
            if (spread > 0)
                yield return new Violation(Id, $"{rank.Key}: loads from {loads.Min()} to {loads.Max()} sections", [], Units: spread);
        }
    }
}

/// <summary>
/// SC-018 (weight 400, D-16, D-47): in final-year clash groups, one unit per pair of required courses where every
/// section of one overlaps every section of the other, so no student can take both. Every placeholder of the group
/// counts, agreed or proposed (D-65).
/// </summary>
public sealed class GraduatingStudents : IRule
{
    public const int FinalYear = 4;
    public string Id => "SC-018";
    public RuleKind Kind => RuleKind.Soft;

    /// <summary>
    /// The courses of a final-year group that are compared, for the evaluator and CP-SAT alike: the required ones of the
    /// study plan, and the placeholders, which are in the group but not in the plan data (D-65).
    /// </summary>
    public static bool Counts(ClashGroupInfo group, CourseInfo course) => course.IsPlaceholder || group.RequiredCourseIds.Contains(course.Id);

    public IEnumerable<Violation> Check(EvaluationContext ctx)
    {
        var byCourse = ctx.Items.Where(i => i.Pattern is not null).GroupBy(i => i.Course.Id).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var g in ctx.Instance.ClashGroups.Where(g => g.YearLevel == FinalYear))
        {
            var required = g.CourseIds.Where(c => byCourse.ContainsKey(c) && Counts(g, ctx.Courses[c])).ToList();
            for (var a = 0; a < required.Count; a++)
                for (var b = a + 1; b < required.Count; b++)
                {
                    var x = byCourse[required[a]]; var y = byCourse[required[b]];
                    if (x.All(i => y.All(i.Overlaps)))
                        yield return new Violation(Id, $"{g.Name}: {x[0].Course.Label} and {y[0].Course.Label} always clash",
                            x.Concat(y).Select(i => i.Section.Id).ToList());
                }
        }
    }
}

/// <summary>
/// SC-019 (weight 300, D-17, D-47): one unit per clash group with no clash-free choice of sections that uses at most
/// two day patterns. Placeholders count, agreed or proposed (D-65). A Bootcamp counts as one day pair, that of its
/// 3-hour blocks; its session day is free, but the session still has to be free of clashes (D-66).
/// </summary>
public sealed class TwoDayPairs : IRule
{
    public const int MaxPatterns = 2;
    public string Id => "SC-019";
    public RuleKind Kind => RuleKind.Soft;
    public IEnumerable<Violation> Check(EvaluationContext ctx)
    {
        var byCourse = ctx.Items.Where(i => i.Pattern is not null).GroupBy(i => i.Course.Id).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var g in ctx.Instance.ClashGroups)
        {
            var options = g.CourseIds.Where(byCourse.ContainsKey).Select(c => byCourse[c]).OrderBy(l => l.Count).ToList();
            if (options.Count == 0 || Search(options, 0, [], [])) continue;
            yield return new Violation(Id, $"{g.Name}: no clash-free choice within two day pairs", []);
        }
    }

    /// <summary>
    /// What counts as one day pair, for the evaluator and CP-SAT alike: the days of the ordinary pattern or of the Bootcamp
    /// blocks, without the session day. So SUN/WED+TUE and SUN/WED are the same pair (D-66).
    /// </summary>
    public static TeachingDays DayPair(PatternInfo pattern) => pattern.Days;

    private static bool Search(List<List<Item>> options, int k, List<Item> chosen, Dictionary<TeachingDays, int> pairs)
    {
        if (k == options.Count) return true;
        foreach (var c in options[k])
        {
            var pair = DayPair(c.Pattern!);
            if (!pairs.ContainsKey(pair) && pairs.Count >= MaxPatterns) continue;
            if (chosen.Any(x => x.Overlaps(c))) continue;
            chosen.Add(c); pairs[pair] = pairs.GetValueOrDefault(pair) + 1;
            if (Search(options, k + 1, chosen, pairs)) return true;
            chosen.RemoveAt(chosen.Count - 1);
            if (--pairs[pair] == 0) pairs.Remove(pair);
        }
        return false;
    }
}

/// <summary>SC-020 (weight 40, D-47): one unit per section an instructor teaches of one course beyond the second.</summary>
public sealed class SpreadAcrossInstructors : IRule
{
    public const int Free = 2;
    public string Id => "SC-020";
    public RuleKind Kind => RuleKind.Soft;
    public IEnumerable<Violation> Check(EvaluationContext ctx) =>
        ctx.Items.Where(i => i.Instructor is not null).GroupBy(i => (i.Instructor!, i.Course))
            .Select(g => (g.Key, N: g.Select(i => i.Section.Id).Distinct().Count()))
            .Where(x => x.N > Free)
            .Select(x => new Violation(Id, $"{x.Key.Item1.Name} teaches {x.N} sections of {x.Key.Course.Label}", [],
                InstructorId: x.Key.Item1.Id, Units: x.N - Free));
}

/// <summary>SC-023 (proposed weight 20, D-47): one unit per online section not in the last slot (slot 6).</summary>
public sealed class OnlineLastSlot : IRule
{
    public string Id => "SC-023";
    public RuleKind Kind => RuleKind.Soft;
    public IEnumerable<Violation> Check(EvaluationContext ctx) =>
        ctx.Items.Where(i => i.Course.IsOnline && i.FirstSlot != ctx.Instance.SlotCount)
            .Select(i => new Violation(Id, $"{i.Name} (online) is not in the last slot", [i.Section.Id]));
}
