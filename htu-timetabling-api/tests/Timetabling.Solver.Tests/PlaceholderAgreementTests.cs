using Timetabling.Domain;
using Timetabling.Solver.CpSat;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Genetic;
using Timetabling.Solver.Model;

namespace Timetabling.Solver.Tests;

/// <summary>
/// The evaluator, CP-SAT and the GA agree on placeholders and Bootcamp (HC-027, HC-029, FR-056; add-constraint skill): the
/// random small instances with four invented courses of other schools in both clash groups.
/// </summary>
public class PlaceholderAgreementTests
{
    private const int English = 11, Camp = 12, AgreedCamp = 13, Arabic = 14;

    /// <summary>
    /// English: two sections, times proposed. Camp: one or two, proposed, one with a hall. AgreedCamp: agreed time and a hall.
    /// Arabic: an agreed time, and a second section without one.
    /// </summary>
    private static ProblemInstance Random(int seed, bool summer = false)
    {
        var rnd = new Random(seed * 100);
        var i = CpSatAgreementTests.Random(seed);
        static CourseInfo Other(int id, string label, bool camp) =>
            new(id, label, 24, false, false, camp ? 2 : 1, new HashSet<int>()) { IsPlaceholder = true, IsBootcamp = camp };
        var sections = i.Sections.ToList();
        sections.AddRange([
            new(101, English, 1, 0, 0), new(102, English, 2, 0, 0),
            new(103, Camp, 1, 25, 0) { AssignedHallId = 2 },
            new(105, AgreedCamp, 1, 0, 0) { AgreedTime = new StartOption(8, rnd.Next(1, 6), rnd.Next(1, 7)), AssignedHallId = 4 },
            new(106, Arabic, 1, 0, 0) { AgreedTime = new StartOption(rnd.Next(1, 4) + (summer ? 3 : 0), rnd.Next(1, 7)) }, new(107, Arabic, 2, 0, 0)]);
        if (rnd.Next(2) == 0) sections.Add(new(104, Camp, 2, 0, 0));
        return i with
        {
            TermKind = summer ? TermKind.Summer : TermKind.Fall,
            Patterns = summer ? PlaceholderTests.SummerPatterns : PlaceholderTests.Patterns,
            Courses = [.. i.Courses, Other(English, "English", false), Other(Camp, "Camp", true), Other(AgreedCamp, "Camp 2", true), Other(Arabic, "Arabic", false)],
            Sections = sections,
            ClashGroups =
            [
                i.ClashGroups[0] with { CourseIds = [1, 2, 3, English, Camp], RequiredCourseIds = new HashSet<int> { 1, 2, 3 } },
                i.ClashGroups[1] with { CourseIds = [1, 4, 5, AgreedCamp, Arabic], RequiredCourseIds = new HashSet<int> { 1, 4 } },
            ],
        };
    }

    private static EvaluationResult AssertAgrees(ProblemInstance instance, SolveResult r)
    {
        Assert.NotNull(r.Timetable);
        var eval = Evaluator.Default().Evaluate(instance, r.Timetable);
        Assert.True(eval.IsFeasible, string.Join("; ", eval.HardViolations.Select(v => $"{v.RuleId} {v.Message}")));
        Assert.Equal(r.Objective, CpSatScheduler.UnassignedPenalty * eval.UnassignedSectionIds.Count + eval.SoftPenalty);
        var placed = r.Timetable.Placements.ToDictionary(p => p.SectionId);
        Assert.All(instance.Sections.Where(s => s.CourseId > 10), s =>
        {
            var p = placed[s.Id];
            Assert.Null(p.InstructorId);
            Assert.Equal(s.AssignedHallId, p.HallId);
            if (s.AgreedTime is { } agreed) Assert.Equal(agreed, new StartOption(p.PatternId, p.StartSlot, p.SessionSlot));
            Assert.DoesNotContain(s.Id, eval.UnassignedSectionIds);
        });
        return eval;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task CP_SAT_optimum_is_valid_and_scored_the_same_by_the_evaluator(int seed)
    {
        var instance = Random(seed);
        var r = await new CpSatScheduler().SolveAsync(instance, new SolveOptions(TimeLimitSeconds: 60, Workers: 4, Seed: 1), null, CancellationToken.None);
        Assert.Equal(SolveStatus.Optimal, r.Status);
        AssertAgrees(instance, r);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task GA_timetable_is_valid_reproducible_and_never_better_than_the_optimum(int seed)
    {
        var instance = Random(seed);
        Task<SolveResult> Ga(int workers) => new GeneticScheduler().SolveAsync(instance,
            new SolveOptions(60, workers, Seed: 7) { MaxGenerations = 300 }, null, CancellationToken.None);
        var ga = await Ga(4);
        AssertAgrees(instance, ga);
        Assert.Equal(ga.Timetable!.Placements, (await Ga(2)).Timetable!.Placements);   // NFR-010

        var cp = await new CpSatScheduler().SolveAsync(instance, new SolveOptions(60, 4, 1), null, CancellationToken.None);
        Assert.Equal(SolveStatus.Optimal, cp.Status);
        Assert.True(cp.Objective <= ga.Objective, $"GA {ga.Objective} below the CP-SAT optimum {cp.Objective}");
    }

    /// <summary>HC-027, D-65: the same with Bootcamps in a Summer term.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task In_Summer_both_solvers_place_the_Bootcamps_and_agree_with_the_evaluator(int seed)
    {
        var instance = Random(seed, summer: true);
        var cp = await new CpSatScheduler().SolveAsync(instance, new SolveOptions(60, 4, 1), null, CancellationToken.None);
        Assert.Equal(SolveStatus.Optimal, cp.Status);
        var ga = await new GeneticScheduler().SolveAsync(instance, new SolveOptions(60, 4, 7) { MaxGenerations = 300 }, null, CancellationToken.None);
        Assert.True(cp.Objective <= ga.Objective, $"GA {ga.Objective} below the CP-SAT optimum {cp.Objective}");
        foreach (var r in new[] { cp, ga })
        {
            AssertAgrees(instance, r);
            var camps = instance.Sections.Where(s => s.CourseId is Camp or AgreedCamp).Select(s => s.Id).ToHashSet();
            Assert.All(r.Timetable!.Placements, p => Assert.Equal(camps.Contains(p.SectionId), p.PatternId is 7 or 8));
            Assert.DoesNotContain(r.Timetable.Placements, p => p.PatternId is 1 or 2 or 3);
        }
    }

    /// <summary>
    /// D-65, D-66: CP-SAT gives any timetable the evaluator's penalty, not only a good one. Random times, all fixed, with SC-014 and
    /// SC-019 each broken and met. SC-018 can't be broken here: a pair that always clashes also breaks HC-024.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CP_SAT_scores_fixed_placeholder_times_like_the_evaluator(bool summer)
    {
        var rnd = new Random(65);
        var full = Random(1, summer);
        int[] ids = [English, Camp, AgreedCamp, Arabic];
        var open = full with
        {
            Courses = full.Courses.Where(c => ids.Contains(c.Id)).ToList(),
            Sections = full.Sections.Where(s => s.Id is 102 or 103 or 107).Append(new SectionInfo(108, English, 3, 0, 0)).ToList(),
            ClashGroups = [new(1, "Y4", 4, [English, Camp], new HashSet<int>()), new(2, "Y1", 1, [English, Camp, Arabic], new HashSet<int>()), new(3, "Y2", 2, [Arabic, English], new HashSet<int>())],
        };
        var seen = new HashSet<(string, int)>();
        var (found, agreedSeen) = (0, 0);
        while (found < 40)
        {
            var times = Domains.Build(open).ToDictionary(d => d.Section.Id, d => d.Times[rnd.Next(d.Times.Count)]);
            var agreed = rnd.Next(3) == 0;       // the Bootcamp's time agreed instead of locked
            var i = open with
            {
                Sections = open.Sections.Select(s => agreed && s.Id == 103 ? s with { AgreedTime = times[103] } : s).ToList(),
                Locks = times.ToDictionary(t => t.Key, t => new SectionLock(t.Key, true, false, false, t.Value.PatternId, t.Value.Start, null, null) { SessionSlot = t.Value.SessionSlot }),
            };
            var timetable = new Timetable(i.Sections.Select(s => new Placement(s.Id, times[s.Id].PatternId, times[s.Id].Start, s.AssignedHallId, null, times[s.Id].SessionSlot)).ToList());
            var eval = Evaluator.Default().Evaluate(i, timetable);
            if (!eval.IsFeasible) continue;
            found++;
            if (agreed) agreedSeen++;
            var r = await new CpSatScheduler().SolveAsync(i, new SolveOptions(60, 1, 1), null, CancellationToken.None);
            Assert.Equal(SolveStatus.Optimal, r.Status);
            Assert.Equal(timetable.Placements, r.Timetable!.Placements);
            Assert.True(eval.SoftPenalty == r.Objective, $"evaluator {eval.SoftPenalty}, CP-SAT {r.Objective}: {string.Join("; ", timetable.Placements)}");
            foreach (var s in eval.SoftScores) seen.Add((s.RuleId, Math.Min(s.Units, 1)));
        }
        Assert.Subset(seen, new HashSet<(string, int)> { ("SC-014", 0), ("SC-014", 1), ("SC-019", 0), ("SC-019", 1) });
        Assert.InRange(agreedSeen, 1, 39);
    }

    /// <summary>SC-013 (D-59): re-optimising with placeholders, one of them now at another agreed time, so it must change.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Re_optimising_counts_placeholder_changes_alike(int seed)
    {
        var instance = Random(seed);
        var start = (await new CpSatScheduler().SolveAsync(instance, new SolveOptions(60, 4, 1), null, CancellationToken.None)).Timetable!;
        var moved = instance with
        {
            Sections = instance.Sections.Select(s => s is { Id: 105, AgreedTime: { } t } ? s with { AgreedTime = t with { SessionSlot = t.SessionSlot % 6 + 1 } } : s).ToList(),
            Locks = start.Placements.Where(p => p.SectionId is 101 or 103)
                .ToDictionary(p => p.SectionId, p => new SectionLock(p.SectionId, true, false, false, p.PatternId, p.StartSlot, null, null) { SessionSlot = p.SessionSlot }),
        };
        moved = moved.ReoptimisedFrom(start, 700);
        foreach (var r in new[]
        {
            await new CpSatScheduler().SolveAsync(moved, new SolveOptions(60, 4, 1) { Hint = start }, null, CancellationToken.None),
            await new GeneticScheduler().SolveAsync(moved, new SolveOptions(60, 4, 1) { MaxGenerations = 200, Hint = start }, null, CancellationToken.None),
        })
        {
            var eval = AssertAgrees(moved, r);
            var changes = ChangeCounts.Between(start, r.Timetable!, moved.OnlineSectionIds());
            Assert.True(changes.Total >= 1);
            Assert.Equal(700L * changes.Total, eval.SoftScores.Single(s => s.RuleId == "SC-013").Penalty);
        }
    }
}
