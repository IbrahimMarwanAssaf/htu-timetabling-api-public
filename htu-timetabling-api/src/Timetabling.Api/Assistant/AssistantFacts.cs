using System.Globalization;
using System.Text.RegularExpressions;
using Timetabling.Api.Controllers;
using Timetabling.Domain;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Model;

namespace Timetabling.Api.Assistant;

/// <summary>What the server knows about the chosen version, everything from the shared evaluator and the A1–A6 code.</summary>
public sealed record AssistantVersion(
    TermKind TermKind, int AcademicYearStart, VersionStatus Status, VersionOrigin Origin,
    ProblemInstance Instance, EvaluationContext Context, EvaluationResult Result, VersionsController.AcceptanceDto Acceptance, AssistantGrid Grid);

/// <summary>
/// Writes the facts for one question (FR-045, NFR-009), with the lines of the timetable that fit it (D-73): readable lines with real names, for the user to check. The
/// version's name is free text and stays out, and so do ranks (NFR-015). Lists are cut to the size limit, the part
/// about the question first, and a cut list says so.
/// </summary>
public static partial class AssistantFacts
{
    /// <summary>Short names of the rules in spec §10 and §11.</summary>
    private static readonly Dictionary<string, string> RuleNames = new()
    {
        ["HC-001"] = "an instructor is in one place at a time", ["HC-002"] = "a hall holds one section at a time", ["HC-004"] = "the hall has enough seats",
        ["HC-006"] = "no section when the instructor is unavailable", ["HC-008"] = "every section is scheduled exactly once",
        ["HC-009"] = "instructors teach only courses they are eligible for", ["HC-010"] = "maximum sections and courses per instructor",
        ["HC-011"] = "maximum students per section", ["HC-012"] = "an allowed day pair of the term, in the same slot", ["HC-013"] = "a 3-hour block uses two slots in a row, inside the six slots",
        ["HC-014"] = "locked and agreed values stay", ["HC-021"] = "fixed halls of a course", ["HC-022"] = "fixed halls of IoT", ["HC-023"] = "computer halls",
        ["HC-024"] = "a student group has a clash-free choice of sections", ["HC-027"] = "Bootcamp day pattern", ["HC-028"] = "only online sections have no hall",
        ["HC-029"] = "placeholder sections use no SCI instructor, and a hall only if one is assigned",
        ["SC-001"] = "preferred time slots", ["SC-002"] = "avoid Saturday for instructors who answered no", ["SC-004"] = "courses the instructor ticked",
        ["SC-009"] = "at most 10 empty seats", ["SC-011"] = "balanced loads within a rank", ["SC-013"] = "few changes when optimising again",
        ["SC-014"] = "avoid the overflow slot", ["SC-018"] = "required courses of the final year don't always clash", ["SC-019"] = "a student group fits in two day pairs",
        ["SC-020"] = "sections of a course spread over instructors", ["SC-022"] = "minimum load", ["SC-023"] = "online sections in the last slot",
    };

    /// <summary>Words of a question that point to rules, so that their violations come first.</summary>
    private static readonly (string Word, string[] Rules)[] Topics =
    [
        ("saturday", ["SC-002"]), ("prefer", ["SC-001"]), ("double", ["HC-001"]), ("seat", ["HC-004", "SC-009"]),
        ("hall", ["HC-002", "HC-004", "HC-021", "HC-022", "HC-023", "HC-028"]), ("room", ["HC-002", "HC-004", "HC-021", "HC-022", "HC-023", "HC-028"]),
        ("clash", ["HC-001", "HC-002", "HC-024", "SC-018"]), ("student", ["HC-024", "SC-018", "SC-019"]), ("graduat", ["SC-018"]),
        ("unavailable", ["HC-006"]), ("eligible", ["HC-009"]), ("ticked", ["SC-004"]), ("load", ["HC-010", "SC-011", "SC-022"]),
        ("minimum", ["SC-022"]), ("maximum", ["HC-010"]), ("lock", ["HC-014"]), ("computer", ["HC-023"]), ("bootcamp", ["HC-027"]),
        ("online", ["SC-023"]), ("16:00", ["SC-014"]), ("overflow", ["SC-014"]), ("change", ["SC-013"]),
    ];

    private const int MaxUnassignedNames = 60;

    /// <param name="mentioned">The instructors the question names.</param>
    /// <param name="history">The earlier messages, oldest first; what they name counts too, but less than the question (D-72).</param>
    /// <param name="mentionedBefore">The instructors the earlier messages name, without those of the question.</param>
    /// <param name="peopleIn">The instructors a text names.</param>
    /// <param name="nameOf">The name of an instructor, deactivated ones included.</param>
    public static IReadOnlyList<string> Build(AssistantVersion v, string question, IReadOnlySet<int> mentioned,
        IReadOnlyList<AssistantExchange> history, IReadOnlyList<int> mentionedBefore, Func<string, IReadOnlySet<int>> peopleIn, Func<int, string> nameOf, int maxCharacters)
    {
        var (result, a) = (v.Result, v.Acceptance);
        var facts = new List<string>
        {
            $"The timetable is for {v.TermKind} {v.AcademicYearStart}/{(v.AcademicYearStart + 1) % 100:00}. Its status is {Words(v.Status)}; {Origin(v.Origin)}. The weights are those of the default template.",
            result.IsFeasible
                ? "Hard rules: no hard rule is broken."
                : $"Hard rules: {Count(result.HardViolations.Count, "violation")} in total. " + string.Join("; ",
                    a.A1HardByRule.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => $"{Rule(r.Key)}: {r.Value}")) + ".",
            $"Soft goals: the total penalty is {result.SoftPenalty}; lower is better.",
        };
        facts.AddRange(result.SoftScores.OrderByDescending(s => s.Penalty).Select(s =>
            $"Soft goal {Rule(s.RuleId)}: weight {s.Weight}, units {s.Units}, penalty {s.Penalty}."));
        if (v.Instance.Instructors.Any(i => i.Preference?.Priority == PreferencePriority.Course))
            facts.Add("For instructors who put the course before the time, the weights of SC-001 and SC-004 are swapped, so the penalty is not always weight times units (SC-003).");
        facts.AddRange(
        [
            $"Acceptance A1, hard violations: {a.A1HardViolations}; the target is 0: {Met(a.A1Pass)}.",
            $"Acceptance A2, double bookings of instructors: {a.A2DoubleBookings}; the target is 0: {Met(a.A2Pass)}.",
            $"Acceptance A3, sections in preferred slots: {a.A3SectionsInPreferredSlot} of {a.A3SectionsWithPreference} ({Percent(a.A3PreferredShare)}); the target is at least {Percent(AcceptanceTargets.MinPreferredShare)}: {Met(a.A3Pass)}.",
            $"Acceptance A4, Saturday sections of instructors who answered no: {a.A4SaturdayBreaches} ({a.A4InstructorsNoSaturday} instructors answered no); the target is below {AcceptanceTargets.SaturdayBreachesBelow}: {Met(a.A4Pass)}.",
            $"Acceptance A5, sections without an instructor: {a.A5Unassigned}; the target is below {AcceptanceTargets.UnassignedBelow}: {Met(a.A5Pass)}.",
            a is { A6RunSeconds: { } seconds, A6Pass: { } fast }
                ? $"Acceptance A6, time of the optimisation run: {seconds.ToString("0.#", CultureInfo.InvariantCulture)} seconds; the target is at most {AcceptanceTargets.MaxRunSeconds:0}: {Met(fast)}."
                : "Acceptance A6, time of the optimisation run: not available, because "
                    + (v.Origin is VersionOrigin.CpSat or VersionOrigin.Genetic ? "the run time was not recorded for this version." : "no optimisation run made this version."),
        ]);

        const int perLine = 3;   // the list mark and the line end in the message
        const int notes = 7 * 110;   // kept free for "This list was shortened" of each of the seven lists below
        var left = maxCharacters - notes - facts.Sum(f => f.Length + perLine);
        bool Fits(string line)
        {
            if (line.Length + perLine > left) return false;
            facts.Add(line);
            left -= line.Length + perLine;
            return true;
        }
        void AddList(string what, IReadOnlyList<string> lines)
        {
            var shown = lines.TakeWhile(Fits).Count();
            if (shown < lines.Count) facts.Add($"This list was shortened: {shown} of {lines.Count} lines are shown for {what}.");
        }

        var loads = v.Context.SectionLoads();
        string Load(InstructorInfo i) => $"Load of {i.Name}: {Count(loads.GetValueOrDefault(i.Id), "section")} (minimum {i.MinSections}, maximum {i.MaxSections}).";
        var all = result.HardViolations.Select(x => (Violation: x, Hard: true)).Concat(result.SoftViolations.Select(x => (Violation: x, Hard: false))).ToList();

        // 1. What the question is about.
        var inTerm = v.Instance.Instructors.ToDictionary(i => i.Id);
        string About(int id) =>
            (inTerm.TryGetValue(id, out var i) ? Load(i) : $"{nameOf(id)} is deactivated or not available in this term.")
            + (all.Any(x => x.Violation.InstructorId == id) ? "" : $" No violation names {nameOf(id)}.");
        AddList("the instructors in the question", mentioned.Select(About).ToList());
        AddList("the instructors in the earlier messages", mentionedBefore.Select(About).ToList());
        var timetable = new AssistantTimetable(v, v.Grid, nameOf);
        var relevance = Relevance(timetable, v, question, question, mentioned);
        // An answer of the assistant touches many rules, so only the earlier questions say what the topic was.
        var earlier = Relevance(timetable, v, string.Join('\n', history.Select(e => e.Question)), string.Join('\n', history.Select(e => $"{e.Question}\n{e.Answer}")), mentionedBefore.ToHashSet());
        var scored = all.Select(x => (Item: x, Score: 100 * relevance(x.Violation) + earlier(x.Violation))).ToList();
        // The violations about the question leave room for its timetable lines, up to two thirds of what is left (D-73).
        var lines = timetable.Choose(question, mentioned, history, peopleIn);
        var reserved = Math.Max(0, Math.Min(left * 2 / 3, lines.Write(left, perLine).Sum(l => l.Length + perLine) + AssistantTimetable.Choice.Spare));
        left -= reserved;
        AddList("violations about the question", scored.Where(x => x.Score > 0).OrderByDescending(x => x.Score).Select(x => Line(x.Item)).ToList());
        left += reserved;
        const int forResults = 700;   // for the sections without an instructor and the first loads
        foreach (var line in lines.Write(Math.Max(reserved, left - forResults), perLine)) Fits(line);

        // 2. The rest, most important first.
        if (result.UnassignedSectionIds.Count > 0)
        {
            var names = result.UnassignedSectionIds.Select(id => v.Context.Sections[id]).OrderBy(s => v.Context.Courses[s.CourseId].Label, StringComparer.Ordinal).ThenBy(s => s.Number)
                .Select(s => $"{v.Context.Courses[s.CourseId].Label} {s.Number}").ToList();
            AddList("sections without an instructor", [$"Sections without an instructor: {string.Join(", ", names.Take(MaxUnassignedNames))}"
                + (names.Count > MaxUnassignedNames ? $". This list was shortened: {MaxUnassignedNames} of {names.Count} sections are shown." : ".")]);
        }
        var rest = scored.Where(x => x.Score == 0).Select(x => x.Item).ToList();
        void AddHard() => AddList("other hard violations", rest.Where(x => x.Hard).Select(Line).ToList());
        // A version with many hard violations would leave no room for the loads, so they wait unless the question is about them.
        var hardFirst = new[] { "hard", "rule", "violation", "break", "broken" }.Any(w => question.Contains(w, StringComparison.OrdinalIgnoreCase));
        if (hardFirst) AddHard();
        // By load, not by name: the order of the alphabet would help to guess who a code is.
        AddList("the loads of the other instructors", v.Instance.Instructors.Where(i => !mentioned.Contains(i.Id) && !mentionedBefore.Contains(i.Id)).OrderByDescending(i => loads.GetValueOrDefault(i.Id))
            .ThenBy(i => i.MaxSections).ThenBy(_ => Random.Shared.Next()).Select(Load).ToList());
        if (!hardFirst) AddHard();
        AddList("other soft violations", rest.Where(x => !x.Hard).OrderByDescending(x => Weight(v, x.Violation)).Select(Line).ToList());
        return facts;
    }

    private static string Line((Violation Violation, bool Hard) x)
    {
        // SC-011 starts its message with the rank. Ranks are not sent (NFR-015).
        var message = x.Violation.RuleId == "SC-011" ? "instructors of one rank" + x.Violation.Message[x.Violation.Message.IndexOf(':')..] : x.Violation.Message;
        return $"{(x.Hard ? "Hard" : "Soft")} violation {x.Violation.RuleId}: {message}{(x.Violation.Units > 1 ? $" ({x.Violation.Units} units)" : "")}.";
    }

    /// <summary>Only for the order of the list; penalties come from the evaluator's scores.</summary>
    private static int Weight(AssistantVersion v, Violation x) => x.Weight ?? (v.Instance.Rules.TryGetValue(x.RuleId, out var rule) ? rule.Weight ?? 0 : 0);

    /// <summary>How much a violation has to do with the question: the people, courses and halls in it count more than its topic.</summary>
    private static Func<Violation, int> Relevance(AssistantTimetable timetable, AssistantVersion v, string topics, string things, IReadOnlySet<int> mentioned)
    {
        var rules = RuleId().Matches(topics).Select(m => $"{m.Groups[1].Value.ToUpperInvariant()}-{int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture):000}").ToHashSet();
        rules.UnionWith(Topics.Where(t => topics.Contains(t.Word, StringComparison.OrdinalIgnoreCase)).SelectMany(t => t.Rules));
        var (courses, exact, halls) = timetable.Find(things);
        var allCourses = courses.Concat(exact.Select(id => v.Context.Sections[id].CourseId)).ToHashSet();
        var ofCourse = v.Instance.Sections.Where(s => allCourses.Contains(s.CourseId)).Select(s => s.Id).ToHashSet();
        return x => (rules.Contains(x.RuleId) ? 1 : 0)
            + (x.InstructorId is { } i && mentioned.Contains(i) ? 4 : 0)
            + (x.HallId is { } h && halls.Contains(h) ? 2 : 0)
            + (x.SectionIds.Any(exact.Contains) ? 3 : x.SectionIds.Any(ofCourse.Contains) ? 2 : 0);
    }

    private static string Rule(string id) => RuleNames.TryGetValue(id, out var name) ? $"{id} ({name})" : id;
    private static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
    private static string Met(bool pass) => pass ? "met" : "not met";
    private static string Percent(double share) => (share * 100).ToString("0.0", CultureInfo.InvariantCulture) + " %";
    private static string Words(VersionStatus s) => s == VersionStatus.UnderReview ? "Under review" : s.ToString();

    [GeneratedRegex(@"\b(HC|SC)[\s\-]*(\d{1,3})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RuleId();

    private static string Origin(VersionOrigin o) => o switch
    {
        VersionOrigin.Import => "it is the imported manual draft",
        VersionOrigin.Manual => "it is a copy of another version, for editing by hand",
        VersionOrigin.CpSat => "the CP-SAT solver made it",
        _ => "the genetic algorithm made it",
    };
}
