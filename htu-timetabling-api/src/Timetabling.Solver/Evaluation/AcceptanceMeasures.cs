using Timetabling.Solver.Model;

namespace Timetabling.Solver.Evaluation;

/// <summary>
/// Acceptance measures A1–A5 of spec §19.1 (RPT-011), computed only from the shared evaluator's result.
/// A6 (run time) comes from the solver.
/// </summary>
public sealed record AcceptanceMeasures(
    IReadOnlyDictionary<string, int> HardByRule,
    int DoubleBookings,
    int SectionsWithPreference,
    int SectionsInPreferredSlot,
    int SaturdayBreaches,
    int Unassigned,
    long SoftPenalty,
    IReadOnlyList<SoftScore> SoftScores)
{
    public int HardTotal => HardByRule.Values.Sum();
    public double PreferredShare => SectionsWithPreference == 0 ? 0 : (double)SectionsInPreferredSlot / SectionsWithPreference;

    /// <summary>
    /// How many of the instance's instructors (the term's active ones) answered 'No' to Saturday: the set SC-002 and A4
    /// count against (§19.1, D-25). 0 means A4 has nothing to count.
    /// </summary>
    public static int InstructorsAnsweredNoToSaturday(ProblemInstance instance) =>
        instance.Instructors.Count(i => i.Preference is { OkWithSaturday: false });

    public static AcceptanceMeasures From(ProblemInstance instance, Timetable timetable, EvaluationResult r)
    {
        var instructors = instance.Instructors.ToDictionary(i => i.Id);
        var placeholders = instance.Courses.Where(c => c.IsPlaceholder).Select(c => c.Id).ToHashSet();   // never in A3 (HC-029)
        var placeholderSections = instance.Sections.Where(s => placeholders.Contains(s.CourseId)).Select(s => s.Id).ToHashSet();
        var withPref = timetable.Placements.Count(p => !placeholderSections.Contains(p.SectionId) && p.InstructorId is { } i && instructors.TryGetValue(i, out var t)
                                                        && t.Preference is { PreferredSlots.Count: > 0 });
        // Counted with the rules themselves, not from r.SoftViolations: a template may switch SC-001 or SC-002 off, and
        // A3 and A4 must not become 100 % and 0 because nobody scored them (§19.1).
        var ctx = new EvaluationContext(instance, timetable);
        var notPref = new PreferredSlots().Check(ctx).Count();
        return new AcceptanceMeasures(
            r.HardViolations.GroupBy(v => v.RuleId).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count()),
            r.HardViolations.Count(v => v.RuleId == "HC-001"),
            withPref, withPref - notPref,
            new AvoidSaturday().Check(ctx).Count(),
            r.UnassignedSectionIds.Count,
            r.SoftPenalty, r.SoftScores);
    }
}
