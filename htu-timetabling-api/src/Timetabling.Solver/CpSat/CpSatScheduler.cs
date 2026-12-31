using Google.OrTools.Sat;
using Timetabling.Domain;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Model;

namespace Timetabling.Solver.CpSat;

/// <summary>
/// OR-Tools CP-SAT model of the HTU timetable (cp-sat-timetabling skill, D-36). It encodes the same hard rules and
/// soft penalty units as the shared evaluator (<see cref="Rules"/>), so the evaluator's soft penalty equals the
/// objective minus <see cref="UnassignedPenalty"/> × unassigned sections (agreement test, add-constraint skill).
/// Locks (HC-014) fix the variables through the shared <see cref="Domains"/>: a locked part has a single option.
/// A placeholder (HC-029) has time variables and, if a hall is assigned, one fixed hall variable, but no instructor. Of
/// the soft goals it takes part in SC-013, SC-018, SC-019 and, with a proposed time, SC-014 (D-65).
/// Bootcamp (HC-027) needs no rule of its own: its time options include the session.
/// </summary>
public sealed class CpSatScheduler : IScheduler
{
    /// <summary>Cost of leaving a section without instructor: above every soft weight combined (FR-058).</summary>
    public const long UnassignedPenalty = 1_000_000;

    public Task<SolveResult> SolveAsync(ProblemInstance instance, SolveOptions options, IProgress<SolveProgress>? progress, CancellationToken ct) =>
        Task.Run(() => Solve(instance, options, progress, ct), CancellationToken.None);

    private static readonly TeachingDays[] Days =
        [TeachingDays.Sat, TeachingDays.Sun, TeachingDays.Mon, TeachingDays.Tue, TeachingDays.Wed, TeachingDays.Thu];

    private sealed record TimeOption(PatternInfo Pattern, int Start, BoolVar Var, int Last, int? Session)
    {
        /// <summary>With this option the section is taught on day d in slot k; the Bootcamp session counts too (HC-027).</summary>
        public bool Covers(TeachingDays d, int k) =>
            Pattern.Days.HasFlag(d) && Start <= k && k <= Last || Pattern.SessionDay == d && Session == k;
    }

    private static SolveResult Solve(ProblemInstance inst, SolveOptions options, IProgress<SolveProgress>? progress, CancellationToken ct)
    {
        // A6 / NFR-002: the time limit covers the whole run, model building included.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var m = new CpModel();
        var obj = LinearExpr.NewBuilder();
        long W(string id) => inst.Rules.TryGetValue(id, out var c) && c.Enabled && c.Weight is { } w ? w : 0;

        var courses = inst.Courses.ToDictionary(c => c.Id);
        var sections = inst.Sections.ToList();
        var patterns = inst.Patterns.ToDictionary(p => p.Id);
        // Shared domains (also used by the GA); a locked part keeps only its locked value (HC-014, FR-035).
        var domains = Domains.Build(inst).ToDictionary(d => d.Section.Id);
        if (domains.Values.Any(d => d.IsEmpty))   // validator case, e.g. a lock outside the domain
            return new SolveResult(SolveStatus.Infeasible, null, 0, 0, clock.Elapsed.TotalSeconds, "CP-SAT");

        // ---- time: x[s,p,k], exactly one (HC-008, HC-012, HC-013, HC-020)
        var time = new Dictionary<int, List<TimeOption>>();
        foreach (var s in sections)
        {
            var len = courses[s.CourseId].MeetingSlots;
            var list = domains[s.Id].Times
                .Select(t => new TimeOption(patterns[t.PatternId], t.Start, m.NewBoolVar($"x_{s.Id}_{t.PatternId}_{t.Start}{(t.SessionSlot is { } k ? $"_{k}" : "")}"), t.Start + len - 1, t.SessionSlot))
                .ToList();
            m.AddExactlyOne(list.Select(t => t.Var));
            time[s.Id] = list;
        }

        // occ(s, d, k): 0/1 linear expression (exactly one time option is true).
        LinearExpr Occ(int sid, TeachingDays d, int k) =>
            LinearExpr.Sum(time[sid].Where(t => t.Covers(d, k)).Select(t => t.Var));
        bool CanOcc(int sid, TeachingDays d, int k) => time[sid].Any(t => t.Covers(d, k));

        // ---- halls: y[s,h] (HC-004, HC-021, HC-022, HC-023); online sections use no hall (HC-028)
        var hall = new Dictionary<int, Dictionary<int, BoolVar>>();
        foreach (var s in sections)
        {
            if (courses[s.CourseId].IsOnline) continue;
            var placeholder = courses[s.CourseId].IsPlaceholder;
            if (placeholder && s.AssignedHallId is null) continue;                                          // HC-029
            var hallOptions = domains[s.Id].Halls.OfType<int>().ToDictionary(h => h, h => m.NewBoolVar($"y_{s.Id}_{h}"));
            m.AddExactlyOne(hallOptions.Values);
            hall[s.Id] = hallOptions;
            foreach (var (hid, y) in hallOptions)                                                           // SC-009, D-47
                if (!placeholder && inst.Halls.First(h => h.Id == hid).Capacity - s.Size > HallFit.MaxEmptySeats) obj.AddTerm(y, W("SC-009"));
        }
        // HC-002: one section per hall and cell.
        foreach (var h in inst.Halls)
            foreach (var d in Days)
                for (var k = 1; k <= inst.SlotCount; k++)
                {
                    var users = hall.Where(e => e.Value.ContainsKey(h.Id) && CanOcc(e.Key, d, k)).ToList();
                    if (users.Count < 2) continue;
                    var zs = new List<BoolVar>();
                    foreach (var (sid, ys) in users)
                    {
                        var z = m.NewBoolVar("");
                        m.Add(z >= ys[h.Id] + Occ(sid, d, k) - 1);
                        zs.Add(z);
                    }
                    m.AddAtMostOne(zs);
                }

        // ---- instructors: w[s,i] over eligible instructors + unassigned (HC-009, HC-025, FR-058)
        var instr = new Dictionary<int, Dictionary<int, BoolVar>>();
        var unassigned = new Dictionary<int, BoolVar>();
        foreach (var s in sections)
        {
            if (courses[s.CourseId].IsPlaceholder) { instr[s.Id] = []; continue; }   // HC-029: no instructor, never unassigned
            var opts = domains[s.Id].Instructors.OfType<int>().ToDictionary(i => i, i => m.NewBoolVar($"w_{s.Id}_{i}"));
            var none = m.NewBoolVar($"none_{s.Id}");
            m.AddExactlyOne(opts.Values.Append(none));
            if (!domains[s.Id].Instructors.Contains(null)) m.Add(none == 0);   // instructor locked (HC-014)
            obj.AddTerm(none, UnassignedPenalty);
            instr[s.Id] = opts;
            unassigned[s.Id] = none;
        }

        foreach (var i in inst.Instructors)
        {
            var mine = sections.Where(s => instr[s.Id].ContainsKey(i.Id)).ToList();
            var load = LinearExpr.Sum(mine.Select(s => instr[s.Id][i.Id]));

            // HC-001: one section per instructor and cell.
            foreach (var d in Days)
                for (var k = 1; k <= inst.SlotCount; k++)
                {
                    var users = mine.Where(s => CanOcc(s.Id, d, k)).ToList();
                    if (users.Count < 2) continue;
                    var zs = new List<BoolVar>();
                    foreach (var s in users)
                    {
                        var z = m.NewBoolVar("");
                        m.Add(z >= instr[s.Id][i.Id] + Occ(s.Id, d, k) - 1);
                        zs.Add(z);
                    }
                    m.AddAtMostOne(zs);
                }

            // HC-006: never when unavailable.
            foreach (var s in mine)
                foreach (var t in time[s.Id].Where(t => Rules.Days(t.Pattern.Days).Any(d =>
                             Enumerable.Range(t.Start, t.Last - t.Start + 1).Any(k => i.Unavailable.Contains((d, k))))))
                    m.Add(instr[s.Id][i.Id] + t.Var <= 1);

            // HC-010: sections and subjects (§12.4, D-21).
            m.Add(load <= i.MaxSections);
            var subjects = new List<BoolVar>();
            foreach (var byCourse in mine.GroupBy(s => s.CourseId))
            {
                var tc = m.NewBoolVar("");
                foreach (var s in byCourse) m.Add(tc >= instr[s.Id][i.Id]);
                subjects.Add(tc);

                // SC-020: sections of one course beyond the second (D-47).
                if (byCourse.Count() > SpreadAcrossInstructors.Free && W("SC-020") > 0)
                {
                    var excess = m.NewIntVar(0, byCourse.Count(), "");
                    m.Add(excess >= LinearExpr.Sum(byCourse.Select(s => instr[s.Id][i.Id])) - SpreadAcrossInstructors.Free);
                    obj.AddTerm(excess, W("SC-020"));
                }
            }
            m.Add(LinearExpr.Sum(subjects) <= i.MaxSubjects);

            // SC-022: shortfall below the minimum load.
            if (i.MinSections > 0 && W("SC-022") > 0)
            {
                var shortfall = m.NewIntVar(0, i.MinSections, "");
                m.Add(shortfall >= i.MinSections - load);
                obj.AddTerm(shortfall, W("SC-022"));
            }

            // SC-001 / SC-004 with the SC-003 swap for 'Course' priority (D-47); SC-002 Saturday.
            // A goal that is off costs nothing; one that is on takes its weight exactly as the evaluator does.
            long Swapped(string id) => inst.Rules.TryGetValue(id, out var c) && c is { Enabled: true, Weight: { } w } ? Rules.PriorityWeight(inst, i, id) ?? w : 0;
            long w1 = Swapped("SC-001"), w4 = Swapped("SC-004");
            foreach (var s in mine)
            {
                var wv = instr[s.Id][i.Id];
                if (!i.TickedCourseIds.Contains(s.CourseId)) obj.AddTerm(wv, w4);
                if (i.Preference is { PreferredSlots.Count: > 0 } pref && w1 > 0)
                {
                    var bad = time[s.Id].Where(t => Enumerable.Range(t.Start, t.Last - t.Start + 1).Any(k => !pref.PreferredSlots.Contains(k))).ToList();
                    if (bad.Count > 0) Penalise(m, obj, wv, bad.Select(t => t.Var), w1);
                }
                if (i.Preference is { OkWithSaturday: false } && W("SC-002") > 0)
                {
                    var sat = time[s.Id].Where(t => t.Pattern.Days.HasFlag(TeachingDays.Sat)).ToList();
                    if (sat.Count > 0) Penalise(m, obj, wv, sat.Select(t => t.Var), W("SC-002"));
                }
            }
        }

        // ---- time penalties: SC-014 (not online, no agreed time, D-65), SC-023 (online not in the last slot), D-47
        foreach (var s in sections)
        {
            var c = courses[s.CourseId];
            foreach (var t in time[s.Id])
            {
                if (AvoidOverflow.Applies(c, s) && AvoidOverflow.UsesOverflow(inst, t.Start, t.Last, t.Session)) obj.AddTerm(t.Var, W("SC-014"));
                if (c.IsOnline && t.Start != inst.SlotCount) obj.AddTerm(t.Var, W("SC-023"));
            }
        }

        // ---- SC-013: changes against the starting version, only when re-optimising (D-59). A value that is no longer
        // in the section's domain leaves only changed options, so a forced change is counted too.
        if (inst.StartingVersion is { } start && W(MinimalChange.RuleId) is > 0 and var change)
            foreach (var s in sections)
            {
                if (!start.TryGetValue(s.Id, out var from)) continue;
                foreach (var t in time[s.Id])
                    if (MinimalChange.TimeChanged(from, t.Pattern.Id, t.Start, t.Session)) obj.AddTerm(t.Var, change);
                if (hall.TryGetValue(s.Id, out var halls))
                {
                    foreach (var (hid, y) in halls)
                        if (MinimalChange.HallChanged(from, hid, online: false)) obj.AddTerm(y, change);
                }
                else if (MinimalChange.HallChanged(from, null, courses[s.CourseId].IsOnline)) obj.Add(change);   // a placeholder lost its hall; online never counts (D-68)
                foreach (var (iid, w) in instr[s.Id])
                    if (MinimalChange.InstructorChanged(from, iid)) obj.AddTerm(w, change);
                if (MinimalChange.InstructorChanged(from, null))
                {
                    if (unassigned.TryGetValue(s.Id, out var none)) obj.AddTerm(none, change);
                    else obj.Add(change);   // the course became a placeholder
                }
            }

        // ---- SC-011: per rank, highest minus lowest load (D-47)
        if (W("SC-011") > 0)
            foreach (var rank in inst.Instructors.GroupBy(i => i.Rank).Where(g => g.Count() > 1))
            {
                var hi = m.NewIntVar(0, sections.Count, ""); var lo = m.NewIntVar(0, sections.Count, "");
                foreach (var i in rank)
                {
                    var load = LinearExpr.Sum(sections.Where(s => instr[s.Id].ContainsKey(i.Id)).Select(s => instr[s.Id][i.Id]));
                    m.Add(hi >= load); m.Add(lo <= load);
                }
                obj.AddTerm(hi, W("SC-011")); obj.AddTerm(lo, -W("SC-011"));
            }

        // ---- clash groups
        var byCourse2 = sections.GroupBy(s => s.CourseId).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var g in inst.ClashGroups)
        {
            var groupCourses = g.CourseIds.Where(byCourse2.ContainsKey).ToList();

            // HC-024 / HC-030: one representative section per course, pairwise free (D-15, D-44).
            if (groupCourses.Count >= 2) ChoiceExists(m, inst, groupCourses, byCourse2, Occ, CanOcc, time, enforce: null, maxPatterns: null);

            // SC-019: some clash-free choice fits in two day pairs, else one unit (D-47, D-65, D-66).
            if (groupCourses.Count >= 1 && W("SC-019") > 0)
            {
                var ok = m.NewBoolVar("");
                ChoiceExists(m, inst, groupCourses, byCourse2, Occ, CanOcc, time, enforce: ok, maxPatterns: TwoDayPairs.MaxPatterns);
                obj.AddTerm(ok, -W("SC-019"));
                obj.Add(W("SC-019"));
            }

            // SC-018: final-year required pairs where every section pair overlaps (D-16, D-47, D-65).
            if (g.YearLevel == GraduatingStudents.FinalYear && W("SC-018") > 0)
            {
                var req = groupCourses.Where(c => GraduatingStudents.Counts(g, courses[c])).ToList();
                for (var a = 0; a < req.Count; a++)
                    for (var b = a + 1; b < req.Count; b++)
                    {
                        var free = new List<BoolVar>();
                        foreach (var s in byCourse2[req[a]])
                            foreach (var t in byCourse2[req[b]])
                            {
                                var nov = m.NewBoolVar("");   // nov ⇒ s and t never overlap
                                foreach (var d in Days)
                                    for (var k = 1; k <= inst.SlotCount; k++)
                                        if (CanOcc(s.Id, d, k) && CanOcc(t.Id, d, k))
                                            m.Add(Occ(s.Id, d, k) + Occ(t.Id, d, k) <= 1).OnlyEnforceIf(nov);
                                free.Add(nov);
                            }
                        var pen = m.NewBoolVar("");
                        m.Add(pen + LinearExpr.Sum(free) >= 1);
                        obj.AddTerm(pen, W("SC-018"));
                    }
            }
        }

        // ---- hints (e.g. the manual draft)
        if (options.Hint is { } hint)
            foreach (var p in hint.Placements)
            {
                if (!time.TryGetValue(p.SectionId, out var opts)) continue;
                foreach (var t in opts) m.AddHint(t.Var, t.Pattern.Id == p.PatternId && t.Start == p.StartSlot && t.Session == p.SessionSlot ? 1 : 0);
                if (p.HallId is { } h && hall.TryGetValue(p.SectionId, out var hs))
                    foreach (var (hid, y) in hs) m.AddHint(y, hid == h ? 1 : 0);
                if (p.InstructorId is { } ii && instr[p.SectionId].ContainsKey(ii))
                    foreach (var (iid, w) in instr[p.SectionId]) m.AddHint(w, iid == ii ? 1 : 0);
            }

        m.Minimize(obj);

        var remaining = Math.Max(1.0, options.TimeLimitSeconds - clock.Elapsed.TotalSeconds - StopMargin(options.TimeLimitSeconds));
        var solver = new CpSolver
        {
            StringParameters = $"max_time_in_seconds:{remaining.ToString(System.Globalization.CultureInfo.InvariantCulture)} num_workers:{options.Workers} random_seed:{options.Seed} log_search_progress:false",
        };
        // FR-060 cancel: StopSearch only works once Solve has started, so a cancel during model building is checked here
        // and again in the solution callback.
        if (ct.IsCancellationRequested) return new SolveResult(SolveStatus.NoSolution, null, 0, 0, clock.Elapsed.TotalSeconds, "CP-SAT");
        var cb = new ProgressCallback(progress, options.TimeLimitSeconds, clock, ct);
        using var reg = ct.Register(solver.StopSearch);
        var status = solver.Solve(m, cb);

        var mapped = status switch
        {
            CpSolverStatus.Optimal => SolveStatus.Optimal,
            CpSolverStatus.Feasible => SolveStatus.Feasible,
            CpSolverStatus.Infeasible => SolveStatus.Infeasible,
            CpSolverStatus.ModelInvalid => SolveStatus.ModelInvalid,
            _ => SolveStatus.NoSolution,
        };
        if (mapped is not (SolveStatus.Optimal or SolveStatus.Feasible))
            return new SolveResult(mapped, null, 0, 0, clock.Elapsed.TotalSeconds, "CP-SAT");

        var placements = sections.Select(s =>
        {
            var t = time[s.Id].First(o => solver.BooleanValue(o.Var));
            int? h = hall.TryGetValue(s.Id, out var hs) ? hs.First(e => solver.BooleanValue(e.Value)).Key : null;
            int? i = instr[s.Id].Where(e => solver.BooleanValue(e.Value)).Select(e => (int?)e.Key).FirstOrDefault();
            return new Placement(s.Id, t.Pattern.Id, t.Start, h, i, t.Session);
        }).ToList();
        var wall = clock.Elapsed.TotalSeconds;
        // RPT-009: every CP-SAT solution meets the hard rules (they are constraints), so the first one is the first feasible.
        // If OR-Tools reported none through the callback, the end of the run is the earliest time known.
        return new SolveResult(mapped, new Timetable(placements), (long)solver.ObjectiveValue, (long)solver.BestObjectiveBound,
            wall, "CP-SAT", Math.Min(cb.FirstSolutionSeconds ?? wall, wall));
    }

    /// <summary>pen ≥ w + Σ bad − 1: one unit when the instructor teaches the section in a penalised time.</summary>
    private static void Penalise(CpModel m, LinearExprBuilder obj, BoolVar w, IEnumerable<BoolVar> bad, long weight)
    {
        var pen = m.NewBoolVar("");
        m.Add(pen >= w + LinearExpr.Sum(bad) - 1);
        obj.AddTerm(pen, weight);
    }

    /// <summary>
    /// A clash-free choice of one section per course (HC-024). With <paramref name="enforce"/>, only required when
    /// that literal is true; with <paramref name="maxPatterns"/>, the chosen sections use at most that many day pairs
    /// (SC-019, <see cref="TwoDayPairs.DayPair"/>).
    /// </summary>
    private static void ChoiceExists(CpModel m, ProblemInstance inst, List<int> groupCourses, Dictionary<int, List<SectionInfo>> byCourse,
        Func<int, TeachingDays, int, LinearExpr> occ, Func<int, TeachingDays, int, bool> canOcc,
        Dictionary<int, List<TimeOption>> time, BoolVar? enforce, int? maxPatterns)
    {
        var rep = groupCourses.ToDictionary(c => c, c => byCourse[c].ToDictionary(s => s.Id, s => m.NewBoolVar("")));
        foreach (var r in rep.Values) m.AddExactlyOne(r.Values);
        foreach (var d in Days)
            for (var k = 1; k <= inst.SlotCount; k++)
            {
                var us = new List<BoolVar>();
                foreach (var (cid, r) in rep)
                {
                    var cands = r.Where(e => canOcc(e.Key, d, k)).ToList();
                    if (cands.Count == 0) continue;
                    var u = m.NewBoolVar("");
                    foreach (var (sid, rv) in cands) m.Add(u >= rv + occ(sid, d, k) - 1);
                    us.Add(u);
                }
                if (us.Count < 2) continue;
                var ct = m.Add(LinearExpr.Sum(us) <= 1);
                if (enforce is not null) ct.OnlyEnforceIf(enforce);
            }
        if (maxPatterns is null) return;
        var used = inst.Patterns.Where(p => p.Allowed).Select(TwoDayPairs.DayPair).Distinct().ToDictionary(p => p, _ => m.NewBoolVar(""));
        foreach (var r in rep.Values)
            foreach (var (sid, rv) in r)
                foreach (var (pair, uv) in used)
                {
                    var onP = time[sid].Where(t => TwoDayPairs.DayPair(t.Pattern) == pair).Select(t => t.Var).ToList();
                    if (onP.Count > 0) m.Add(uv >= rv + LinearExpr.Sum(onP) - 1);
                }
        var cap = m.Add(LinearExpr.Sum(used.Values) <= maxPatterns.Value);
        if (enforce is not null) cap.OnlyEnforceIf(enforce);
    }

    /// <summary>
    /// Seconds kept free for stopping the search and reading the result, so that a run ends within its limit (NFR-002, A6).
    /// CP-SAT stops 1 to 4 s late in runs of 600 s: 1 % of the limit, at least 2 s.
    /// </summary>
    public static double StopMargin(int timeLimitSeconds) => Math.Max(2.0, timeLimitSeconds * 0.01);

    private sealed class ProgressCallback(IProgress<SolveProgress>? progress, int limit, System.Diagnostics.Stopwatch clock, CancellationToken ct)
        : CpSolverSolutionCallback
    {
        private int _count;
        /// <summary>Time of the first solution on the run's own clock, model building included (RPT-009).</summary>
        public double? FirstSolutionSeconds { get; private set; }
        public override void OnSolutionCallback()
        {
            FirstSolutionSeconds ??= clock.Elapsed.TotalSeconds;
            if (ct.IsCancellationRequested) StopSearch();
            _count++;
            var t = WallTime();
            progress?.Report(new SolveProgress(t, (long)ObjectiveValue(), (long)BestObjectiveBound(), _count, Math.Max(0, limit - t)));
        }
    }
}
