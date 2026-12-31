using System.Diagnostics;
using Timetabling.Solver.CpSat;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Model;

namespace Timetabling.Solver.Genetic;

/// <summary>
/// GA parameters (genetic-algorithm-timetabling skill), recorded by the benchmark (NFR-010). Per generation,
/// <c>LocalSearchTries</c> moves are evaluated in batches of <c>LocalSearchBatch</c>; a child gets 1 to
/// <c>MutationMoves</c> moves. Tuned on Fall 2026/27 with equal numbers of evaluations (15-12-2026).
/// </summary>
public sealed record GeneticParameters(
    int Population = 120, double CrossoverRate = 0.8, int Tournament = 3, double ElitePart = 0.04,
    int StagnationGenerations = 150, int LocalSearchTries = 200, int LocalSearchBatch = 8, int MutationMoves = 3);

/// <summary>
/// A simple memetic genetic algorithm (D-36, D-43) behind the same <see cref="IScheduler"/> as CP-SAT. One gene per
/// section: an index into its time options, hall options and instructor options, built with the same domain filters
/// as CP-SAT, so capacity, computers, fixed halls (HC-004, HC-021…HC-023) and eligibility (HC-009) hold by
/// construction. Locked parts (HC-014) have a one-value domain (<see cref="Domains"/>), so mutation, crossover and
/// repair never change them. A placeholder (HC-029) has only its time gene free; a Bootcamp time option includes the
/// session (HC-027). Fitness comes only from the shared evaluator (NFR-006):
/// <c>HardPenalty × hard violations + CpSatScheduler.UnassignedPenalty × unassigned + soft penalty</c>.
/// Deterministic for a given seed: offspring are bred sequentially from one seeded Random; only evaluation is parallel.
/// The run ends at the time limit, or after <see cref="SolveOptions.MaxGenerations"/> generations for a fully
/// repeatable run (NFR-010): the search itself never reads the clock or the number of workers.
/// </summary>
public sealed class GeneticScheduler(GeneticParameters? parameters = null) : IScheduler
{
    public const long HardPenalty = 10_000_000;
    private readonly GeneticParameters _p = parameters ?? new GeneticParameters();

    public Task<SolveResult> SolveAsync(ProblemInstance instance, SolveOptions options, IProgress<SolveProgress>? progress, CancellationToken ct) =>
        Task.Run(() => Run(instance, options, progress, ct), CancellationToken.None);

    private sealed class Individual(int n)
    {
        public readonly int[] T = new int[n], H = new int[n], I = new int[n];
        public long Fitness = long.MaxValue;
        public int Hard;
        public HashSet<int> Bad = [];   // gene indexes involved in violations
        public Individual Clone()
        {
            var c = new Individual(T.Length) { Fitness = Fitness, Hard = Hard, Bad = [.. Bad] };
            Array.Copy(T, c.T, T.Length); Array.Copy(H, c.H, H.Length); Array.Copy(I, c.I, I.Length);
            return c;
        }
    }

    private SolveResult Run(ProblemInstance inst, SolveOptions options, IProgress<SolveProgress>? progress, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var limit = TimeSpan.FromSeconds(Math.Max(1, options.TimeLimitSeconds - 2));
        if (options.MaxGenerations is < 0) throw new ArgumentOutOfRangeException(nameof(options), "MaxGenerations cannot be negative.");
        var rnd = new Random(options.Seed);
        var evaluations = 0L;
        var evaluator = Evaluator.Default();
        var domains = Domains.Build(inst);   // locked parts have one value (HC-014)
        var n = domains.Length;
        var index = domains.Select((d, k) => (d.Section.Id, k)).ToDictionary(x => x.Id, x => x.k);
        if (domains.Any(d => d.IsEmpty))   // e.g. a lock outside the domain
            return new SolveResult(SolveStatus.Infeasible, null, 0, 0, clock.Elapsed.TotalSeconds, "GA");

        Timetable ToTimetable(Individual x) => new(domains.Select((d, k) =>
            new Placement(d.Section.Id, d.Times[x.T[k]].PatternId, d.Times[x.T[k]].Start, d.Halls[x.H[k]], d.Instructors[x.I[k]], d.Times[x.T[k]].SessionSlot)).ToList());

        void Evaluate(Individual x)
        {
            Interlocked.Increment(ref evaluations);
            var r = evaluator.Evaluate(inst, ToTimetable(x));
            x.Hard = r.HardViolations.Count;
            x.Fitness = HardPenalty * x.Hard + CpSatScheduler.UnassignedPenalty * r.UnassignedSectionIds.Count + r.SoftPenalty;
            x.Bad = r.HardViolations.Concat(r.SoftViolations).SelectMany(v => v.SectionIds)
                .Concat(r.UnassignedSectionIds).Where(index.ContainsKey).Select(id => index[id]).ToHashSet();
        }
        void EvaluateAll(IEnumerable<Individual> xs) =>
            Parallel.ForEach(xs, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.Workers) }, Evaluate);

        var proposer = new MoveProposer(inst, domains);

        // ---- initial population: manual draft (hint) + greedy constructions with random tie-breaks
        var pop = new List<Individual>();
        if (options.Hint is { } hint) pop.Add(FromHint(hint, domains, index, rnd));
        while (pop.Count < _p.Population) pop.Add(Greedy(inst, domains, rnd));
        EvaluateAll(pop);
        pop.Sort((a, b) => a.Fitness.CompareTo(b.Fitness));
        var best = pop[0].Clone();
        // Time to feasible (RPT-009): when the best individual first has no hard violations; may be the initial population.
        double? firstFeasibleSeconds = best.Hard == 0 ? clock.Elapsed.TotalSeconds : null;
        int generation = 0, sinceImprovement = 0, improvements = 0;
        var lastReport = TimeSpan.Zero;

        bool More() => options.MaxGenerations is { } max ? generation < max : clock.Elapsed < limit;
        double Eta() => options.MaxGenerations is { } max
            ? clock.Elapsed.TotalSeconds / Math.Max(1, generation) * (max - generation)
            : Math.Max(0, limit.TotalSeconds - clock.Elapsed.TotalSeconds);
        var reportedFeasible = false;

        while (More() && !ct.IsCancellationRequested)
        {
            generation++;
            var elite = Math.Max(1, (int)(_p.Population * _p.ElitePart));
            var next = pop.Take(elite).Select(x => x.Clone()).ToList();
            var children = new List<Individual>();
            while (next.Count + children.Count < _p.Population)
            {
                var a = Tournament(pop, rnd); var b = Tournament(pop, rnd);
                var child = rnd.NextDouble() < _p.CrossoverRate ? Crossover(a, b, domains, rnd) : a.Clone();
                Mutate(child, a.Bad, domains, proposer, rnd);
                children.Add(child);
            }
            EvaluateAll(children);
            next.AddRange(children);
            next.Sort((x, y) => x.Fitness.CompareTo(y.Fitness));

            // Memetic step on the best individual: targeted moves on genes in violations (repair / local search).
            next[0] = LocalSearch(next[0], domains, proposer, rnd, EvaluateAll);
            next.Sort((x, y) => x.Fitness.CompareTo(y.Fitness));
            pop = next;

            if (pop[0].Fitness < best.Fitness)
            {
                best = pop[0].Clone(); sinceImprovement = 0; improvements++;
                if (best.Hard == 0) firstFeasibleSeconds ??= clock.Elapsed.TotalSeconds;
            }
            else if (++sinceImprovement >= _p.StagnationGenerations)
            {
                // Diversity: rebuild the worse half, keep the rest.
                for (var k = _p.Population / 2; k < pop.Count; k++) pop[k] = Greedy(inst, domains, rnd);
                EvaluateAll(pop.Skip(_p.Population / 2));
                pop.Sort((x, y) => x.Fitness.CompareTo(y.Fitness));
                sinceImprovement = 0;
            }

            // Every 2 s, and at once for the first timetable without hard violations (time to feasible, RPT-009).
            var firstFeasible = best.Hard == 0 && !reportedFeasible;
            if (progress is not null && (firstFeasible || clock.Elapsed - lastReport > TimeSpan.FromSeconds(2)))
            {
                reportedFeasible |= firstFeasible;
                lastReport = clock.Elapsed;
                progress.Report(new SolveProgress(clock.Elapsed.TotalSeconds, best.Fitness, 0, improvements, Eta()));
            }
        }

        var status = best.Hard == 0 ? SolveStatus.Feasible : SolveStatus.NoSolution;
        return new SolveResult(status, ToTimetable(best), best.Fitness, 0, clock.Elapsed.TotalSeconds, $"GA (generations {generation}, evaluations {evaluations}, seed {options.Seed})",
            best.Hard == 0 ? firstFeasibleSeconds : null);
    }

    /// <summary>Greedy construction: most constrained sections first, least-conflicting value, random ties.</summary>
    private static Individual Greedy(ProblemInstance inst, SectionDomain[] domains, Random rnd)
    {
        var patterns = inst.Patterns.ToDictionary(p => p.Id);
        var meeting = inst.Courses.ToDictionary(c => c.Id, c => c.MeetingSlots);
        var x = new Individual(domains.Length);
        var hallUse = new HashSet<(int, int, int)>();       // hall, day bit, slot
        var instrUse = new HashSet<(int, int, int)>();
        var load = new Dictionary<int, int>();
        var limits = inst.Instructors.ToDictionary(i => i.Id, i => i.MaxSections);
        IEnumerable<(int Day, int Slot)> Cells(SectionDomain d, int t)
        {
            var (p, k, session) = d.Times[t];
            foreach (var (day, slot) in patterns[p].Cells(k, meeting[d.Section.CourseId], session)) yield return ((int)day, slot);
        }

        var order = Enumerable.Range(0, domains.Length)
            .OrderBy(k => domains[k].Halls.Count * (domains[k].Instructors.Count)).ThenBy(_ => rnd.Next()).ToList();
        foreach (var k in order)
        {
            var d = domains[k];
            int bestT = 0, bestH = 0, bestI = d.Instructors.Count - 1, bestCost = int.MaxValue;
            for (var trial = 0; trial < 30; trial++)
            {
                int t = rnd.Next(d.Times.Count), h = rnd.Next(d.Halls.Count), i = rnd.Next(d.Instructors.Count);
                var cells = Cells(d, t).ToList();
                var cost = 0;
                if (d.Halls[h] is { } hid) cost += cells.Count(c => hallUse.Contains((hid, c.Day, c.Slot))) * 10;
                if (d.Instructors[i] is { } iid)
                {
                    cost += cells.Count(c => instrUse.Contains((iid, c.Day, c.Slot))) * 10;
                    if (load.GetValueOrDefault(iid) >= limits[iid]) cost += 10;
                }
                else if (!d.Course.IsPlaceholder) cost += 5;   // prefer assigning someone
                if (cost < bestCost) (bestT, bestH, bestI, bestCost) = (t, h, i, cost);
                if (cost == 0) break;
            }
            x.T[k] = bestT; x.H[k] = bestH; x.I[k] = bestI;
            foreach (var c in Cells(d, bestT))
            {
                if (d.Halls[bestH] is { } hid) hallUse.Add((hid, c.Day, c.Slot));
                if (d.Instructors[bestI] is { } iid) instrUse.Add((iid, c.Day, c.Slot));
            }
            if (d.Instructors[bestI] is { } ii) load[ii] = load.GetValueOrDefault(ii) + 1;
        }
        return x;
    }

    private static Individual FromHint(Timetable hint, SectionDomain[] domains, Dictionary<int, int> index, Random rnd)
    {
        var x = new Individual(domains.Length);
        for (var k = 0; k < domains.Length; k++)
        {
            var d = domains[k];
            x.T[k] = rnd.Next(d.Times.Count); x.H[k] = rnd.Next(d.Halls.Count); x.I[k] = d.Instructors.Count - 1;
        }
        foreach (var p in hint.Placements.Where(p => index.ContainsKey(p.SectionId)))
        {
            var k = index[p.SectionId]; var d = domains[k];
            var t = IndexOf(d.Times, new StartOption(p.PatternId, p.StartSlot, p.SessionSlot)); if (t >= 0) x.T[k] = t;
            var h = IndexOf(d.Halls, p.HallId); if (h >= 0) x.H[k] = h;
            var i = IndexOf(d.Instructors, p.InstructorId); if (i >= 0) x.I[k] = i;
        }
        return x;
    }

    private static int IndexOf<T>(IReadOnlyList<T> list, T value)
    {
        for (var k = 0; k < list.Count; k++) if (EqualityComparer<T>.Default.Equals(list[k], value)) return k;
        return -1;
    }

    private Individual Tournament(List<Individual> pop, Random rnd)
    {
        var best = pop[rnd.Next(pop.Count)];
        for (var k = 1; k < _p.Tournament; k++)
        {
            var c = pop[rnd.Next(pop.Count)];
            if (c.Fitness < best.Fitness) best = c;
        }
        return best;
    }

    /// <summary>Uniform crossover per course group, so sections of one course travel together.</summary>
    private static Individual Crossover(Individual a, Individual b, SectionDomain[] domains, Random rnd)
    {
        var child = a.Clone();
        foreach (var group in Enumerable.Range(0, domains.Length).GroupBy(k => domains[k].Section.CourseId))
        {
            if (rnd.Next(2) == 0) continue;
            foreach (var k in group) { child.T[k] = b.T[k]; child.H[k] = b.H[k]; child.I[k] = b.I[k]; }
        }
        child.Fitness = long.MaxValue;
        return child;
    }

    /// <summary>A few moves per child, half of them around sections in the parent's violations.</summary>
    private void Mutate(Individual x, HashSet<int> parentBad, SectionDomain[] domains, MoveProposer proposer, Random rnd)
    {
        var bad = parentBad.ToList();
        for (var m = rnd.Next(1, _p.MutationMoves + 1); m > 0; m--)
            Move(x, bad.Count > 0 && rnd.Next(2) > 0 ? bad[rnd.Next(bad.Count)] : rnd.Next(domains.Length), domains, proposer, rnd);
        x.Fitness = long.MaxValue;
    }

    /// <summary>A clash-free move around section k, or a random change of one of its parts when there is none.</summary>
    private static void Move(Individual x, int k, SectionDomain[] domains, MoveProposer proposer, Random rnd)
    {
        if (proposer.HasStart && rnd.Next(3) == 0 && proposer.Restore(x.T, x.H, x.I, k, rnd)) return;   // SC-013
        if (!proposer.Propose(x.T, x.H, x.I, k, rnd)) MoveGene(x, k, domains[k], rnd);
    }

    private static void MoveGene(Individual x, int k, SectionDomain d, Random rnd)
    {
        switch (rnd.Next(3))
        {
            case 0: x.T[k] = rnd.Next(d.Times.Count); break;
            case 1: x.H[k] = rnd.Next(d.Halls.Count); break;
            default: x.I[k] = rnd.Next(d.Instructors.Count); break;
        }
    }

    /// <summary>
    /// Repair / local search: in each round a fixed number of candidate moves, mostly around sections in violations,
    /// is evaluated in parallel; the best one is kept if it is not worse (equal scores let the search drift on a
    /// plateau). The batch size does not depend on the workers, so the result does not either (NFR-010).
    /// </summary>
    private Individual LocalSearch(Individual x, SectionDomain[] domains, MoveProposer proposer, Random rnd, Action<IEnumerable<Individual>> evaluateAll)
    {
        for (var tries = 0; tries < _p.LocalSearchTries; tries += _p.LocalSearchBatch)
        {
            var bad = x.Bad.ToList();
            var batch = new List<Individual>(_p.LocalSearchBatch);
            while (batch.Count < _p.LocalSearchBatch)
            {
                // A quarter of the moves start anywhere: load goals (SC-011, SC-020, SC-022) name no section.
                var k = bad.Count > 0 && rnd.Next(4) > 0 ? bad[rnd.Next(bad.Count)] : rnd.Next(domains.Length);
                var y = x.Clone();
                Move(y, k, domains, proposer, rnd);
                batch.Add(y);
            }
            evaluateAll(batch);
            var best = batch.MinBy(y => y.Fitness)!;
            if (best.Fitness <= x.Fitness) x = best;
        }
        return x;
    }
}
