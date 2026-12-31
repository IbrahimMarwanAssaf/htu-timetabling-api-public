using Timetabling.Solver.CpSat;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Genetic;
using Timetabling.Solver.Model;

namespace Timetabling.Solver.Tests;

/// <summary>
/// HC-014 locks (FR-034, FR-035, D-27; add-constraint skill): the evaluator reports a changed locked value, CP-SAT
/// fixes locked variables and still agrees with the evaluator, and the GA never changes a locked gene.
/// </summary>
public class LockTests
{
    private static IEnumerable<Violation> Hc014(ProblemInstance i, Timetable t) =>
        Evaluator.Default().Evaluate(i, t).HardViolations.Where(v => v.RuleId == "HC-014");

    /// <summary>
    /// Locks that differ from the unlocked optimum where possible: section A's time, section B's hall and section C's
    /// instructor, each set to another value of its domain. This forces both solvers to honour the lock.
    /// </summary>
    private static ProblemInstance WithForcedLocks(ProblemInstance inst, Timetable optimum)
    {
        var domains = Domains.Build(inst).ToDictionary(d => d.Section.Id);
        var placed = optimum.Placements.ToDictionary(p => p.SectionId);
        var locks = new Dictionary<int, SectionLock>();

        var a = inst.Sections[0];
        var time = domains[a.Id].Times.First(t => t != (placed[a.Id].PatternId, placed[a.Id].StartSlot));
        locks[a.Id] = new SectionLock(a.Id, true, false, false, time.PatternId, time.Start, null, null);

        var b = inst.Sections.First(s => s.Id != a.Id && domains[s.Id].Halls.Count > 1);
        var hall = domains[b.Id].Halls.First(h => h != placed[b.Id].HallId);
        locks[b.Id] = new SectionLock(b.Id, false, true, false, 0, 0, hall, null);

        var c = inst.Sections.First(s => s.Id != a.Id && s.Id != b.Id && domains[s.Id].Instructors.Count > 2);
        var teacher = domains[c.Id].Instructors.First(i => i is not null && i != placed[c.Id].InstructorId);
        locks[c.Id] = new SectionLock(c.Id, false, false, true, 0, 0, null, teacher);

        return inst with { Locks = locks };
    }

    private static void AssertLocksKept(ProblemInstance inst, Timetable t)
    {
        var placed = t.Placements.ToDictionary(p => p.SectionId);
        foreach (var l in inst.Locks.Values)
        {
            var p = placed[l.SectionId];
            if (l.Time) Assert.Equal((l.PatternId, l.StartSlot), (p.PatternId, p.StartSlot));
            if (l.Hall) Assert.Equal(l.HallId, p.HallId);
            if (l.Instructor) Assert.Equal(l.InstructorId, p.InstructorId);
        }
        Assert.Empty(Hc014(inst, t));
    }

    [Fact]
    public void HC_014_reports_each_changed_locked_part()
    {
        var inst = CpSatAgreementTests.Random(1);
        var s = inst.Sections[0];
        var locked = inst with { Locks = new Dictionary<int, SectionLock> { [s.Id] = new(s.Id, true, true, true, 1, 2, 1, 1) } };

        Assert.Empty(Hc014(locked, new Timetable([new Placement(s.Id, 1, 2, 1, 1)])));
        var moved = Hc014(locked, new Timetable([new Placement(s.Id, 2, 2, 3, null)])).ToList();
        Assert.Equal(3, moved.Count);
        Assert.All(moved, v => Assert.Equal([s.Id], v.SectionIds));
        // Without locks nothing is checked.
        Assert.Empty(Hc014(inst, new Timetable([new Placement(s.Id, 2, 2, 3, null)])));
    }

    [Fact]
    public async Task A_lock_outside_the_domain_empties_it_and_both_solvers_report_infeasible()
    {
        var inst = CpSatAgreementTests.Random(1);
        var foc = inst.Sections.First(s => s.CourseId == 3);   // FoC: fixed hall 3 only (HC-021)
        var locked = inst with { Locks = new Dictionary<int, SectionLock> { [foc.Id] = new(foc.Id, false, true, false, 0, 0, 2, null) } };

        Assert.True(Domains.Build(locked).Single(d => d.Section.Id == foc.Id).IsEmpty);
        Assert.Equal(["HC-021", "HC-023"],   // R27: not FoC's fixed hall, and no computers
            Domains.CheckHall(locked, foc, locked.Courses.Single(c => c.Id == 3), 2).Select(p => p.RuleId).Order().ToArray());
        Assert.Equal(SolveStatus.Infeasible,
            (await new CpSatScheduler().SolveAsync(locked, new SolveOptions(10, 2, 1), null, CancellationToken.None)).Status);
        Assert.Equal(SolveStatus.Infeasible,
            (await new GeneticScheduler().SolveAsync(locked, new SolveOptions(2, 2, 1), null, CancellationToken.None)).Status);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task CP_SAT_keeps_locked_values_and_agrees_with_the_evaluator(int seed)
    {
        var inst = CpSatAgreementTests.Random(seed);
        var free = await new CpSatScheduler().SolveAsync(inst, new SolveOptions(60, 8, 1), null, CancellationToken.None);
        var locked = WithForcedLocks(inst, free.Timetable!);

        var r = await new CpSatScheduler().SolveAsync(locked, new SolveOptions(60, 8, 1), null, CancellationToken.None);

        Assert.Equal(SolveStatus.Optimal, r.Status);
        AssertLocksKept(locked, r.Timetable!);
        var eval = Evaluator.Default().Evaluate(locked, r.Timetable!);
        Assert.True(eval.IsFeasible, string.Join("; ", eval.HardViolations.Select(v => $"{v.RuleId} {v.Message}")));
        Assert.Equal(r.Objective - CpSatScheduler.UnassignedPenalty * eval.UnassignedSectionIds.Count, eval.SoftPenalty);
        // Locks can only cost: the locked optimum is never better than the free one.
        Assert.True(r.Objective >= free.Objective);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task GA_never_changes_a_locked_gene(int seed)
    {
        var inst = CpSatAgreementTests.Random(seed);
        var free = await new CpSatScheduler().SolveAsync(inst, new SolveOptions(60, 8, 1), null, CancellationToken.None);
        var locked = WithForcedLocks(inst, free.Timetable!);

        // The hint is the free optimum, which breaks every lock: the GA must still keep the locked values.
        var ga = await new GeneticScheduler().SolveAsync(locked, new SolveOptions(4, 4, 7) { Hint = free.Timetable }, null, CancellationToken.None);

        AssertLocksKept(locked, ga.Timetable!);
        var eval = Evaluator.Default().Evaluate(locked, ga.Timetable!);
        Assert.Equal(ga.Objective,
            GeneticScheduler.HardPenalty * eval.HardViolations.Count + CpSatScheduler.UnassignedPenalty * eval.UnassignedSectionIds.Count + eval.SoftPenalty);
    }

    /// <summary>The manual draft puts online sections in halls; a lock on such a hall must not block a re-optimisation (D-68, HC-014).</summary>
    [Fact]
    public async Task A_locked_hall_of_an_online_section_is_ignored()
    {
        var inst = CpSatAgreementTests.Random(1);
        var online = inst.OnlineSectionIds().First();
        var locked = inst with { Locks = new Dictionary<int, SectionLock> { [online] = new(online, false, true, false, 0, 0, inst.Halls[0].Id, null) } };
        foreach (var r in new[]
        {
            await new CpSatScheduler().SolveAsync(locked, new SolveOptions(60, 8, 1), null, CancellationToken.None),
            await new GeneticScheduler().SolveAsync(locked, new SolveOptions(60, 4, 1) { MaxGenerations = 100 }, null, CancellationToken.None),
        })
        {
            Assert.NotNull(r.Timetable);
            Assert.DoesNotContain(Evaluator.Default().Evaluate(locked, r.Timetable!).HardViolations, v => v.RuleId == "HC-014");
        }
    }
}
