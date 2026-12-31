using System.Globalization;
using System.Text;
using Timetabling.Solver.Evaluation;

namespace Timetabling.Solver.Benchmarking;

/// <summary>
/// The CSV file of a benchmark (RPT-009): one line per run with its full settings, the manual draft first.
/// Comma-separated, invariant numbers, empty = not available. It also holds everything needed to continue an
/// interrupted benchmark: <see cref="Read"/> gives back the finished runs.
/// </summary>
public static class BenchmarkCsv
{
    private const string ManualDraft = "Manual draft";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static readonly string[] Columns =
    [
        "solver", "seed", "template", "snapshot", "solver_build", "time_limit_s", "generation_limit", "workers", "commit", "finished_at", "status", "detail",
        "a1_hard_violations", "a1_by_rule", "a2_double_bookings", "a3_in_preferred_slot", "a3_with_preference", "a3_percent", "a4_saturday_breaches",
        "a5_unassigned", "unassigned_section_ids", "a6_wall_s", "first_feasible_s", "all_criteria_passed", "soft_penalty",
    ];

    public static string Write(BenchmarkHeader h, AcceptanceMeasures? manual, IReadOnlyList<BenchmarkRun> runs)
    {
        var goals = BenchmarkReport.Goals(manual, runs).Select(g => g.Id).ToList();
        var b = new StringBuilder();
        void Row(IEnumerable<object?> cells) => b.Append(string.Join(',', cells.Select(Cell))).Append("\r\n");
        Row([.. Columns, .. goals.Select(g => $"penalty_{g}"), .. goals.Select(g => $"units_{g}")]);

        IEnumerable<object?> Measured(AcceptanceMeasures? m, IReadOnlyList<int>? unassigned, double? wall, double? feasible, string? passed) =>
        [
            m?.HardTotal, m is null ? null : BenchmarkReport.HardByRule(m), m?.DoubleBookings, m?.SectionsInPreferredSlot, m?.SectionsWithPreference,
            BenchmarkReport.Share(m), m?.SaturdayBreaches, m?.Unassigned, unassigned is null ? null : string.Join(' ', unassigned),
            wall, feasible, passed, m?.SoftPenalty,
            .. goals.Select(g => (object?)BenchmarkReport.Score(m, g)?.Penalty), .. goals.Select(g => (object?)BenchmarkReport.Score(m, g)?.Units),
        ];

        if (manual is not null)
            Row([ManualDraft, null, h.Template, h.Snapshot, null, null, null, null, null, null, null, null, .. Measured(manual, null, null, null, null)]);
        foreach (var r in runs)
            Row([r.Solver, r.Seed, h.Template, h.Snapshot, h.SolverBuild, h.LimitOf(r.Solver).Seconds, h.LimitOf(r.Solver).Generations, h.Workers,
                r.Commit, r.FinishedAt.ToString("O", Inv), r.Status.ToString(), r.Engine,
                .. Measured(r.Measures, r.UnassignedSectionIds, r.WallSeconds, r.SecondsToFeasible, BenchmarkReport.PassesAll(r) ? "yes" : "no")]);
        return b.ToString();
    }

    /// <summary>
    /// The finished runs in a file written by <see cref="Write"/> with the same snapshot, solver build, template, limits
    /// and workers as <paramref name="h"/>.
    /// </summary>
    /// <param name="weight">Template weight of a soft goal; part of the snapshot, so it is equal for every run.</param>
    /// <exception cref="InvalidDataException">
    /// The file is damaged, was changed by another program, or holds a run with other settings. Stopping is safer than
    /// repeating or overwriting hours of work, or mixing runs that cannot be compared.
    /// </exception>
    public static IReadOnlyList<BenchmarkRun> Read(string csv, BenchmarkHeader h, Func<string, int> weight)
    {
        var lines = Parse(csv.TrimStart('﻿'));
        if (lines.Count == 0 || !lines[0].Take(Columns.Length).SequenceEqual(Columns)) throw new InvalidDataException("unexpected column headings");
        var column = lines[0].Select((name, n) => (name, n)).ToDictionary(x => x.name, x => x.n);
        var goals = lines[0].Where(c => c.StartsWith("penalty_", StringComparison.Ordinal)).Select(c => c["penalty_".Length..]).ToList();
        var runs = new List<BenchmarkRun>();
        for (var n = 1; n < lines.Count; n++)
        {
            var line = lines[n];
            if (line.Count != column.Count) throw new InvalidDataException($"line {n + 1} has {line.Count} of {column.Count} columns");
            string Text(string c) => line[column[c]];
            if (Text("solver") == ManualDraft) continue;
            try
            {
                runs.Add(ReadRun(Text, n + 1, h, goals, weight));
            }
            catch (Exception e) when (e is FormatException or OverflowException or ArgumentException or KeyNotFoundException or IndexOutOfRangeException)
            {
                throw new InvalidDataException($"line {n + 1}: {e.Message}", e);
            }
        }
        if (runs.GroupBy(r => (r.Solver, r.Seed)).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new InvalidDataException($"{twice.Key.Solver} seed {twice.Key.Seed} appears twice");
        return runs;
    }

    private static BenchmarkRun ReadRun(Func<string, string> text, int line, BenchmarkHeader h, IReadOnlyList<string> goals, Func<string, int> weight)
    {
        long Whole(string c) => long.Parse(text(c), NumberStyles.None, Inv);
        int Int(string c) => int.Parse(text(c), NumberStyles.None, Inv);
        double? Double(string c) => text(c) is "" ? null : double.Parse(text(c), NumberStyles.AllowDecimalPoint, Inv);

        var limit = h.LimitOf(text("solver"));
        if ((text("template"), text("snapshot"), text("solver_build"), text("time_limit_s"), text("generation_limit"), text("workers"))
            != (h.Template, h.Snapshot, h.SolverBuild, Cell(limit.Seconds), Cell(limit.Generations), Cell(h.Workers)))
            throw new InvalidDataException($"line {line} was run with other settings");

        AcceptanceMeasures? measures = null;
        if (text("a1_hard_violations") is not "")
        {
            var hard = text("a1_by_rule").Split("; ", StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(' '))
                .ToDictionary(x => x[0], x => int.Parse(x[1], NumberStyles.None, Inv));
            var scores = goals.Select(g => new SoftScore(g, weight(g), Int($"units_{g}"), Whole($"penalty_{g}"))).ToList();
            measures = new AcceptanceMeasures(hard, Int("a2_double_bookings"), Int("a3_with_preference"), Int("a3_in_preferred_slot"),
                Int("a4_saturday_breaches"), Int("a5_unassigned"), Whole("soft_penalty"), scores);
            if (measures.HardTotal != Int("a1_hard_violations") || scores.Sum(s => s.Penalty) != measures.SoftPenalty)
                throw new InvalidDataException($"line {line}: the totals do not match their parts");
        }
        return new BenchmarkRun(text("solver"), Int("seed"), Enum.Parse<SolveStatus>(text("status")), text("detail"),
            Double("a6_wall_s") ?? throw new InvalidDataException($"line {line} has no run time"), Double("first_feasible_s"), measures,
            text("unassigned_section_ids").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => int.Parse(x, NumberStyles.None, Inv)).ToList(),
            text("commit"), DateTimeOffset.Parse(text("finished_at"), Inv));
    }

    private static string Cell(object? v)
    {
        var s = v switch { null => "", double d => d.ToString("0.###", Inv), IFormattable f => f.ToString(null, Inv), _ => v.ToString()! };
        return s.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
    }

    private static List<List<string>> Parse(string csv)
    {
        var lines = new List<List<string>>();
        var line = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < csv.Length; i++)
        {
            var c = csv[i];
            if (quoted)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < csv.Length && csv[i + 1] == '"') { cell.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { line.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n') { line.Add(cell.ToString()); cell.Clear(); lines.Add(line); line = []; }
            else if (c != '\r') cell.Append(c);
        }
        if (quoted || cell.Length > 0 || line.Count > 0) throw new InvalidDataException("the last line is incomplete");
        return lines;
    }
}
