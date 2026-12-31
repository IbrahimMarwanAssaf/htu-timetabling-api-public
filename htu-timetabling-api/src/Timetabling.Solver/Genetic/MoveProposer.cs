using System.Numerics;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Model;

namespace Timetabling.Solver.Genetic;

/// <summary>
/// Suggests local-search moves for the GA that keep halls and instructors free of clashes: move one section's time,
/// hall and instructor together, push another section out of its place, or swap two sections. It only proposes; whether
/// a move is better is decided by the shared evaluator alone (NFR-006). Values come from the section domains, so
/// locked parts (HC-014, one value) never change.
/// </summary>
internal sealed class MoveProposer
{
    private const int Attempts = 40;
    private readonly SectionDomain[] _domains;
    private readonly ulong[][] _cells;                 // [gene][time option] → occupied cells, one bit per day and slot
    private readonly int[][] _halls, _instructors;     // [gene][option] → dense index, −1 for none
    private readonly int[] _maxSections, _maxSubjects;
    private readonly ulong[] _unavailable;             // HC-006
    private readonly ulong[] _hallBusy, _instructorBusy;
    private readonly int[] _load;
    private readonly (int T, int H, int I)[]? _start;  // [gene] → options of the starting version, −1 = nothing to keep (SC-013)
    private int[] _t = [], _h = [], _i = [];

    public MoveProposer(ProblemInstance inst, SectionDomain[] domains)
    {
        _domains = domains;
        var patterns = inst.Patterns.ToDictionary(p => p.Id);
        // 6 days × 6 slots fit in 64 bits. With more than 10 slots bits would coincide: proposals get worse, scores do not.
        ulong Cells(Domain.TeachingDays days, int first, int length) => Rules.Days(days).Aggregate(0UL, (m, d) =>
            Enumerable.Range(first - 1, length).Aggregate(m, (x, s) => x | 1UL << (BitOperations.TrailingZeroCount((int)d) * inst.SlotCount + s)));
        _cells = domains.Select(d => d.Times.Select(t => Cells(patterns[t.PatternId].Days, t.Start, d.Course.MeetingSlots)
            | (t.SessionSlot is { } s ? Cells(patterns[t.PatternId].SessionDay, s, 1) : 0UL)).ToArray()).ToArray();   // HC-027
        var hall = inst.Halls.Select((h, n) => (h.Id, n)).ToDictionary(x => x.Id, x => x.n);
        var instructor = inst.Instructors.Select((i, n) => (i.Id, n)).ToDictionary(x => x.Id, x => x.n);
        _halls = domains.Select(d => d.Halls.Select(h => h is { } id ? hall[id] : -1).ToArray()).ToArray();
        _instructors = domains.Select(d => d.Instructors.Select(i => i is { } id ? instructor[id] : -1).ToArray()).ToArray();
        _maxSections = inst.Instructors.Select(i => i.MaxSections).ToArray();
        _maxSubjects = inst.Instructors.Select(i => i.MaxSubjects).ToArray();
        _unavailable = inst.Instructors.Select(i => i.Unavailable.Aggregate(0UL, (m, u) => m | Cells(u.Day, u.Slot, 1))).ToArray();
        _hallBusy = new ulong[inst.Halls.Count];
        _instructorBusy = new ulong[inst.Instructors.Count];
        _load = new int[inst.Instructors.Count];
        _start = inst.StartingVersion is not { } start ? null : domains.Select(d => !start.TryGetValue(d.Section.Id, out var p) ? (-1, -1, -1)
            : (IndexOf(d.Times, new StartOption(p.PatternId, p.StartSlot, p.SessionSlot)),
               p.HallId is null ? -1 : d.Halls.ToList().IndexOf(p.HallId),
               p.InstructorId is null ? -1 : d.Instructors.ToList().IndexOf(p.InstructorId))).ToArray();
    }

    /// <summary>True when re-optimising (SC-013). Normal runs must not draw an extra random number, so they stay exactly the same.</summary>
    public bool HasStart => _start is not null;

    /// <summary>
    /// SC-013 (D-59): gives section <paramref name="k"/> back one changed part of the starting version, or all of them.
    /// Only when re-optimising; false = nothing to restore. It may create a clash, which the evaluator then rejects.
    /// </summary>
    public bool Restore(int[] t, int[] h, int[] i, int k, Random rnd)
    {
        if (_start is null) return false;
        var (st, sh, si) = _start[k];
        bool time = st >= 0 && st != t[k], hall = sh >= 0 && sh != h[k], instructor = si >= 0 && si != i[k];
        if (!time && !hall && !instructor) return false;
        var part = rnd.Next(6);             // 0–2: that part only; otherwise all
        var all = part > 2 || !(part == 0 ? time : part == 1 ? hall : instructor);
        if (time && (all || part == 0)) t[k] = st;
        if (hall && (all || part == 1)) h[k] = sh;
        if (instructor && (all || part == 2)) i[k] = si;
        return true;
    }

    /// <summary>Changes the genes (time, hall, instructor option per section) around section <paramref name="k"/>; false = no move found.</summary>
    public bool Propose(int[] t, int[] h, int[] i, int k, Random rnd)
    {
        (_t, _h, _i) = (t, h, i);
        var kind = rnd.Next(100);
        if (kind < 55) { Occupy(k, -1); return Place(k, rnd); }
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var j = rnd.Next(t.Length);
            if (j == k) continue;
            Occupy(k, j);
            if (kind < 70 ? PushOut(k, j, rnd) : kind < 85 ? SwapInstructors(k, j) : SwapPlaces(k, j)) return true;
        }
        return false;
    }

    /// <summary>Occupancy of every hall and instructor without sections k and j, which are about to move.</summary>
    private void Occupy(int k, int j)
    {
        Array.Clear(_hallBusy);
        Array.Clear(_load);
        _unavailable.CopyTo(_instructorBusy, 0);
        for (var g = 0; g < _t.Length; g++) if (g != k && g != j) Add(g);
    }

    private void Add(int g)
    {
        var cells = _cells[g][_t[g]];
        if (_halls[g][_h[g]] is >= 0 and var h) _hallBusy[h] |= cells;
        if (_instructors[g][_i[g]] is >= 0 and var i) { _instructorBusy[i] |= cells; _load[i]++; }
    }

    private bool HallFree(int g, int hall, ulong cells) => _halls[g][hall] is var h && (h < 0 || (_hallBusy[h] & cells) == 0);

    /// <summary>Free at that time and within the rank limits (HC-010); <paramref name="other"/> is the second moving section.</summary>
    private bool InstructorFree(int g, int option, ulong cells, int other = -1)
    {
        var i = _instructors[g][option];
        if (i < 0) return true;
        if ((_instructorBusy[i] & cells) != 0 || _load[i] >= _maxSections[i]) return false;
        var course = _domains[g].Course.Id;
        var subjects = new HashSet<int>();
        for (var x = 0; x < _t.Length; x++)
            if (x != g && x != other && _instructors[x][_i[x]] == i) subjects.Add(_domains[x].Course.Id);
        return subjects.Contains(course) || subjects.Count < _maxSubjects[i];
    }

    /// <summary>A random free combination of time, hall and instructor for section k; parts are often kept as they are.</summary>
    private bool Place(int k, Random rnd, int other = -1)
    {
        var d = _domains[k];
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var i = _instructors[k][_i[k]] >= 0 && rnd.Next(2) == 0 ? _i[k] : rnd.Next(d.Instructors.Count);
            if (_instructors[k][i] < 0 && _instructors[k][_i[k]] >= 0) continue;   // never unassign on purpose (FR-058)
            var t = rnd.Next(4) == 0 ? _t[k] : rnd.Next(d.Times.Count);
            var cells = _cells[k][t];
            if (!InstructorFree(k, i, cells, other)) continue;
            var h = _h[k];
            if (rnd.Next(4) == 0 || !HallFree(k, h, cells))
            {
                var start = rnd.Next(d.Halls.Count);
                h = -1;
                for (var n = 0; n < d.Halls.Count && h < 0; n++)
                    if ((start + n) % d.Halls.Count is var c && HallFree(k, c, cells)) h = c;
                if (h < 0) continue;
            }
            if (t == _t[k] && h == _h[k] && i == _i[k]) continue;
            (_t[k], _h[k], _i[k]) = (t, h, i);
            return true;
        }
        return false;
    }

    /// <summary>Section k takes j's time (and hall, and instructor where needed); j moves to a free place.</summary>
    private bool PushOut(int k, int j, Random rnd)
    {
        var t = IndexOf(_domains[k].Times, _domains[j].Times[_t[j]]);
        if (t < 0) return false;
        var cells = _cells[k][t];
        var h = Array.IndexOf(_halls[k], _halls[j][_h[j]]);
        if (h < 0 || !HallFree(k, h, cells)) h = _h[k];
        if (!HallFree(k, h, cells)) return false;
        var i = _i[k];
        if (_instructors[k][i] < 0 || rnd.Next(2) == 0 || !InstructorFree(k, i, cells, j)) i = Array.IndexOf(_instructors[k], _instructors[j][_i[j]]);
        if (i < 0 || !InstructorFree(k, i, cells, j)) return false;
        var old = (_t[k], _h[k], _i[k]);
        (_t[k], _h[k], _i[k]) = (t, h, i);
        Add(k);
        if (Place(j, rnd)) return true;
        (_t[k], _h[k], _i[k]) = old;
        return false;
    }

    private bool SwapInstructors(int k, int j)
    {
        int a = _instructors[k][_i[k]], b = _instructors[j][_i[j]];
        if (a == b) return false;
        int ik = Array.IndexOf(_instructors[k], b), ij = Array.IndexOf(_instructors[j], a);
        if (ik < 0 || ij < 0 || !InstructorFree(k, ik, _cells[k][_t[k]], j) || !InstructorFree(j, ij, _cells[j][_t[j]], k)) return false;
        (_i[k], _i[j]) = (ik, ij);
        return true;
    }

    /// <summary>Swaps the times, and the halls where both sections may use the other's hall.</summary>
    private bool SwapPlaces(int k, int j)
    {
        if (_domains[k].Times[_t[k]] == _domains[j].Times[_t[j]]) return false;
        int tk = IndexOf(_domains[k].Times, _domains[j].Times[_t[j]]), tj = IndexOf(_domains[j].Times, _domains[k].Times[_t[k]]);
        if (tk < 0 || tj < 0) return false;
        int hk = Array.IndexOf(_halls[k], _halls[j][_h[j]]), hj = Array.IndexOf(_halls[j], _halls[k][_h[k]]);
        if (hk < 0 || hj < 0) (hk, hj) = (_h[k], _h[j]);
        ulong ck = _cells[k][tk], cj = _cells[j][tj];
        // Place k first and then test j, because both may have the same instructor or hall.
        if (!HallFree(k, hk, ck) || !InstructorFree(k, _i[k], ck, j)) return false;
        var old = (_t[k], _h[k]);
        (_t[k], _h[k]) = (tk, hk);
        Add(k);
        if (HallFree(j, hj, cj) && InstructorFree(j, _i[j], cj)) { (_t[j], _h[j]) = (tj, hj); return true; }
        (_t[k], _h[k]) = old;
        return false;
    }

    private static int IndexOf(IReadOnlyList<StartOption> list, StartOption value)
    {
        for (var n = 0; n < list.Count; n++) if (list[n] == value) return n;
        return -1;
    }
}
