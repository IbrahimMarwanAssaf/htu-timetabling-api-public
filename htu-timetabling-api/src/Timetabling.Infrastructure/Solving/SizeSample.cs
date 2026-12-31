using System.Numerics;
using Timetabling.Solver.Model;

namespace Timetabling.Infrastructure.Solving;

/// <summary>
/// A smaller, synthetic version of a real term, to measure how the solvers behave on different data sizes (NFR-003,
/// RPT-010). It is never a real timetable problem and never saved.
/// </summary>
public static class SizeSample
{
    /// <summary>
    /// About <paramref name="percent"/> % of the sections, with the instructors who teach them in the manual draft.
    /// Instructors are taken spread over the ranks, each with all their draft sections, until their share is reached;
    /// draft sections without an instructor fill up the rest. So the load per instructor and the share of hard-to-staff
    /// sections stay close to the real term. Halls, times, rules and weights stay as they are. There is no randomness:
    /// the same term and percentage always give the same sample.
    /// </summary>
    public static (ProblemInstance Instance, Timetable Draft) Take(ProblemInstance full, Timetable draft, int percent)
    {
        if (percent is < 1 or > 99) throw new ArgumentOutOfRangeException(nameof(percent), percent, "1 to 99 percent.");
        var known = full.Instructors.Select(i => i.Id).ToHashSet();
        var teacher = draft.Placements.Where(p => p.InstructorId is { } i && known.Contains(i)).ToDictionary(p => p.SectionId, p => p.InstructorId!.Value);
        var bySection = full.Sections.OrderBy(s => s.CourseId).ThenBy(s => s.Number).ThenBy(s => s.Id).ToList();
        var taught = bySection.Where(s => teacher.ContainsKey(s.Id)).ToLookup(s => teacher[s.Id], s => s.Id);

        var total = Share(full.Sections.Count, percent);
        var staffed = Share(taught.Sum(g => g.Count()), percent);
        var (instructors, sections) = (new HashSet<int>(), new HashSet<int>());
        foreach (var i in Spread(full.Instructors.OrderBy(i => i.Rank).ThenBy(i => i.Id).ToList()))
        {
            if (sections.Count + taught[i.Id].Count() > staffed) break;
            instructors.Add(i.Id);
            sections.UnionWith(taught[i.Id]);
        }
        sections.UnionWith(Spread(bySection.Where(s => !teacher.ContainsKey(s.Id)).ToList()).Select(s => s.Id).Take(total - sections.Count));

        var kept = full.Sections.Where(s => sections.Contains(s.Id)).ToList();
        var courses = kept.Select(s => s.CourseId).ToHashSet();
        var instance = full with
        {
            Sections = kept,
            Courses = full.Courses.Where(c => courses.Contains(c.Id)).ToList(),
            Instructors = full.Instructors.Where(i => instructors.Contains(i.Id)).ToList(),
            ClashGroups = full.ClashGroups.Select(g => g with { CourseIds = g.CourseIds.Where(courses.Contains).ToList() })
                .Where(g => g.CourseIds.Count > 0).ToList(),
            Locks = full.Locks.Where(l => sections.Contains(l.Key)).ToDictionary(l => l.Key, l => l.Value),
        };
        return (instance, new Timetable(draft.Placements.Where(p => sections.Contains(p.SectionId)).ToList()));
    }

    private static int Share(int count, int percent) => (int)Math.Round(count * percent / 100.0, MidpointRounding.AwayFromZero);

    /// <summary>The items in an order whose every beginning is spread evenly over the list (bit-reversed positions).</summary>
    private static IEnumerable<T> Spread<T>(IReadOnlyList<T> items)
    {
        var bits = BitOperations.Log2((uint)Math.Max(1, items.Count - 1)) + 1;
        for (var n = 0; n < 1 << bits; n++)
        {
            var at = 0;
            for (var b = 0; b < bits; b++) if ((n >> b & 1) == 1) at |= 1 << (bits - 1 - b);
            if (at < items.Count) yield return items[at];
        }
    }
}
