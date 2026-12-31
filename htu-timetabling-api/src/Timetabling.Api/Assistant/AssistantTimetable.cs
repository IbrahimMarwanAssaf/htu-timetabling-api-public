using System.Globalization;
using System.Text.RegularExpressions;
using Timetabling.Domain;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Model;

namespace Timetabling.Api.Assistant;

/// <summary>A hall's code and the other spellings of it.</summary>
public sealed record HallNames(string Code, IReadOnlyList<string> Aliases);

/// <summary>What the snapshot for the evaluator doesn't hold: the clock times of the slots (D-03), the names of all halls, deactivated ones included, and the names of all courses, also of those that are not offered.</summary>
public sealed record AssistantGrid(
    IReadOnlyList<(TimeOnly Start, TimeOnly End)> Slots, IReadOnlyDictionary<int, HallNames> Halls, IReadOnlyDictionary<int, (string Label, string Title)> Courses)
{
    /// <summary>The administrator may choose another slot than the last one (FR-015); null = the last one.</summary>
    public int? OverflowSlot { get; init; }
}

/// <summary>
/// The lines of the timetable that fit a question (FR-045, D-73): who teaches what, when and where. Never the whole
/// timetable unasked. The items and their days and slots are those of the shared evaluator (NFR-006). Every list says
/// how many sections fit and how many of them are shown, so that a part is not taken for the whole.
/// </summary>
public sealed partial class AssistantTimetable
{
    private static readonly (TeachingDays Day, string Name, string Pattern)[] DayNames =
    [
        (TeachingDays.Sat, "Saturday", "sat(?:urdays?)?"), (TeachingDays.Sun, "Sunday", "sun(?:days?)?"), (TeachingDays.Mon, "Monday", "mon(?:days?)?"),
        (TeachingDays.Tue, "Tuesday", "tue(?:s|sdays?)?"), (TeachingDays.Wed, "Wednesday", "wed(?:nesdays?)?"), (TeachingDays.Thu, "Thursday", "thu(?:rs?|rsdays?)?"),
    ];
    /// <summary>An earlier answer can name everybody; a list for each would leave no room.</summary>
    private const int MaxPeopleOfAnswer = 10;

    private readonly AssistantVersion v;
    private readonly AssistantGrid grid;
    private readonly Func<int, string> nameOf;
    private readonly List<(int Id, Regex Name, bool IsTitle)> courseNames;
    private readonly List<(int Id, Regex Name)> hallNames;
    private readonly ILookup<int, SectionInfo> sectionsOf;
    /// <summary>Every section of the term once, also one that isn't scheduled (then without an item).</summary>
    private readonly List<Entry> entries;

    internal sealed record Entry(SectionInfo Section, CourseInfo Course, Item? Item)
    {
        public string Name => $"{Course.Label} {Section.Number}";
        public int? HallId => Course.IsOnline ? null : Item?.Placement.HallId;   // HC-028: a hall written for an online section is ignored
        /// <summary>Also somebody who is deactivated now. A placeholder has no SCI instructor (HC-029).</summary>
        public int? InstructorId => Course.IsPlaceholder ? null : Item?.Placement.InstructorId;
        public IEnumerable<(TeachingDays Day, int Slot)> Cells => Item is { Pattern: { } p } i ? p.Cells(i.FirstSlot, Course.MeetingSlots, i.Placement.SessionSlot) : [];
    }

    /// <summary>What a text names. An empty part means it says nothing about it.</summary>
    private sealed record Wanted
    {
        public IReadOnlySet<int> People { get; init; } = new HashSet<int>();
        public IReadOnlySet<int> Courses { get; init; } = new HashSet<int>();
        /// <summary>Single sections; their course is not in <see cref="Courses"/> then.</summary>
        public IReadOnlySet<int> Sections { get; init; } = new HashSet<int>();
        public IReadOnlySet<int> Halls { get; init; } = new HashSet<int>();
        public TeachingDays Days { get; init; }
        /// <summary>Null = no time named; empty = a time outside the grid.</summary>
        public IReadOnlySet<int>? Slots { get; init; }
        public bool Online { get; init; }
        public bool NotScheduled { get; init; }
        public bool OtherSchools { get; init; }
        public bool Long { get; init; }
        /// <summary>Only narrows something else; alone, the list of sections without an instructor answers it.</summary>
        public bool NoInstructor { get; init; }

        public bool HasCourse => Courses.Count + Sections.Count > 0;
        public bool HasTime => Days != TeachingDays.None || Slots is not null;
        public int Parts => (People.Count > 0 ? 1 : 0) + (HasCourse ? 1 : 0) + (Halls.Count > 0 ? 1 : 0) + (HasTime ? 1 : 0)
            + (Online ? 1 : 0) + (NotScheduled ? 1 : 0) + (OtherSchools ? 1 : 0) + (Long ? 1 : 0);
    }

    internal sealed record Request(string What, IReadOnlyList<Entry> Entries);

    /// <summary>The courses, single sections and halls a text names.</summary>
    public sealed record Named(IReadOnlySet<int> Courses, IReadOnlySet<int> Sections, IReadOnlySet<int> Halls);

    public AssistantTimetable(AssistantVersion version, AssistantGrid grid, Func<int, string> nameOf)
    {
        (v, this.grid, this.nameOf) = (version, grid, nameOf);
        // The longest name first, so that "DB Prog." is not read as "DB".
        courseNames = grid.Courses.SelectMany(c => new[] { (Id: c.Key, Text: c.Value.Label, IsTitle: false), (Id: c.Key, Text: c.Value.Title, IsTitle: true) })
            .Where(c => c.Text.Trim().Length > 0).OrderByDescending(c => c.Text.Length).ThenBy(c => c.IsTitle).Select(c => (c.Id, WholeWord(Same(c.Text).Trim()), c.IsTitle)).ToList();
        hallNames = grid.Halls.SelectMany(h => h.Value.Aliases.Prepend(h.Value.Code).Select(n => (h.Key, WholeWord(n)))).ToList();
        sectionsOf = v.Instance.Sections.ToLookup(s => s.CourseId);
        var items = v.Context.Items.ToLookup(i => i.Section.Id);
        entries = v.Instance.Sections.SelectMany(s => items[s.Id].DefaultIfEmpty<Item?>(null).Select(i => new Entry(s, v.Context.Courses[s.CourseId], i))).ToList();
    }

    /// <summary>The name as a whole word; full stops, hyphens and the width of spaces don't matter: "Adv Prog", "S 207", "s207".</summary>
    private static Regex WholeWord(string name) => new(
        @"(?<![\p{L}\d])" + Regex.Escape(name).Replace(@"\.", @"\.?").Replace(@"\ ", @"\s+").Replace("-", @"[\s\-]?") + @"(?![\p{L}\d])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <param name="Missing">Section numbers that the course doesn't have.</param>
    private sealed record FoundCourses(HashSet<int> Courses, HashSet<int> Sections, List<string> Missing, HashSet<int> ByTitle, HashSet<int> NotOffered);

    private static string Same(string text) => text.Replace("&", "and");

    /// <summary>Also used to choose the violations, so that both lists are about the same things.</summary>
    public Named Find(string text)
    {
        var found = FindCourses(text, new HashSet<int>());
        return new(found.Courses, found.Sections, HallsIn(text));
    }

    private IReadOnlySet<int> HallsIn(string text) => hallNames.Where(h => h.Name.IsMatch(text)).Select(h => h.Id).ToHashSet();

    /// <param name="before">The courses the earlier messages are about, for "And section 3?".</param>
    private FoundCourses FindCourses(string text, IReadOnlySet<int> before)
    {
        text = Same(text);
        var (courses, sections, missing, byTitle, notOffered) = (new HashSet<int>(), new HashSet<int>(), new List<string>(), new HashSet<int>(), new HashSet<int>());
        var loose = AnySection().Matches(text).SelectMany(Numbers).ToList();
        var found = new List<(int Id, List<int> Numbers)>();
        var rest = text;
        foreach (var (id, name, isTitle) in courseNames)
            foreach (var m in name.Matches(rest).Reverse())
            {
                rest = rest[..m.Index] + new string('\u0001', m.Length) + rest[(m.Index + m.Length)..];
                if (isTitle) byTitle.Add(id);
                found.Add((id, Numbers(SectionAfter().Match(text, m.Index + m.Length))));
            }
        if (found.Count == 0 && loose.Count > 0) found.AddRange(before.Select(id => (id, loose)));
        foreach (var course in found.Where(f => v.Context.Courses.ContainsKey(f.Id)).GroupBy(f => f.Id))
        {
            var numbers = course.SelectMany(f => f.Numbers).DefaultIfEmpty(0).Where(n => n > 0).ToList();
            if (numbers.Count == 0) numbers = loose;
            var exact = sectionsOf[course.Key].Where(s => numbers.Contains(s.Number)).ToList();
            sections.UnionWith(exact.Select(s => s.Id));
            missing.AddRange(numbers.Distinct().Except(exact.Select(s => s.Number)).Order().Select(n => $"{v.Context.Courses[course.Key].Label} {n}"));
            if (exact.Count == 0) courses.Add(course.Key);
        }
        notOffered.UnionWith(found.Select(f => f.Id).Where(id => !v.Context.Courses.ContainsKey(id)));
        return new(courses, sections, missing, byTitle, notOffered);
    }

    private static List<int> Numbers(Match m) => m.Success ? m.Groups["n"].Captures.Select(c => int.Parse(c.Value, CultureInfo.InvariantCulture)).ToList() : [];

    private Wanted Read(string text, IReadOnlySet<int> people, FoundCourses named)
    {
        bool Has(string pattern) => Regex.IsMatch(text, $@"\b(?:{pattern})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var courses = named.Courses.ToHashSet();
        if (Has("bootcamps?")) courses.UnionWith(v.Instance.Courses.Where(c => c.IsBootcamp).Select(c => c.Id));
        return new Wanted
        {
            People = people, Courses = courses, Sections = named.Sections, Halls = HallsIn(text), Slots = SlotsIn(text),
            Days = DayNames.Where(d => Has(d.Pattern)).Aggregate(TeachingDays.None, (all, d) => all | d.Day),
            Online = Has("online"), NotScheduled = Has("unscheduled|not scheduled|not placed"), OtherSchools = Has("other schools?|another school|placeholders?"),
            Long = Has("(?:3|three)[ -]hours?"), NoInstructor = Has(@"(?:no|without(?: an?)?|missing(?: an?)?) instructors?|unassigned"),
        };
    }

    // ---------- Times ----------

    /// <summary>The slots that the times in a text touch; null when it names none. "2:30" is read as 14:30, as teaching starts at 08:30.</summary>
    private IReadOnlySet<int>? SlotsIn(string text)
    {
        var slots = new HashSet<int>();
        var named = false;
        void Add(Func<(TimeOnly Start, TimeOnly End), bool> fits)
        {
            named = true;
            slots.UnionWith(Enumerable.Range(1, grid.Slots.Count).Where(i => fits(grid.Slots[i - 1])));
        }

        foreach (Match m in SlotNumber().Matches(text))
            if (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) is >= 1 and var n && n <= grid.Slots.Count) Add(s => s == grid.Slots[n - 1]);
        if (grid.Slots.Count > 0 && OverflowSlot().IsMatch(text)) Add(s => s == grid.Slots[(grid.OverflowSlot ?? grid.Slots.Count) - 1]);
        if (grid.Slots.Count > 0 && LastSlot().IsMatch(text)) Add(s => s == grid.Slots[^1]);
        if (grid.Slots.Count > 0 && FirstSlot().IsMatch(text)) Add(s => s == grid.Slots[0]);

        var times = ClockTime().Matches(text).ToList();
        for (var i = 0; i < times.Count; i++)
        {
            var (m, word) = (times[i], times[i].Groups["word"].Value.ToLowerInvariant());
            if (Time(m) is not { } t) continue;
            if (i + 1 < times.Count && Time(times[i + 1]) is { } end && end > t && (Sure(m) || Sure(times[i + 1]) || word is "from" or "between"))
            {
                var between = text[(m.Index + m.Length)..times[i + 1].Index].Trim().ToLowerInvariant();
                if (between is "-" or "–" or "to" or "until" || between == "and" && word == "between" || between == "" && times[i + 1].Groups["word"].Value.Equals("until", StringComparison.OrdinalIgnoreCase))
                {
                    Add(s => s.Start < end && s.End > t);
                    i++;
                    continue;
                }
            }
            // A bare number is a time only after such a word, and not when it counts something: "after 3 runs".
            if (!Sure(m) && (word is "" or "between" || !EndsThere().IsMatch(text[(m.Index + m.Length)..]))) continue;
            if (word is "after" or "from") Add(s => s.Start >= t);
            else if (word is "before" or "until") Add(s => s.End <= t);
            else if (m.Groups["m"].Success || grid.Slots.Any(s => s.Start <= t && t < s.End)) Add(s => s.Start <= t && t < s.End);
            else Add(s => s.Start > t && s.Start < t.AddHours(1));   // "at 8" is the slot of 08:30
        }
        return named ? slots : null;

        static bool Sure(Match m) => m.Groups["m"].Success || m.Groups["half"].Success;
        static TimeOnly? Time(Match m)
        {
            var hour = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
            var minute = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
            var half = m.Groups["half"].Value.ToLowerInvariant();
            if (half.StartsWith('a') && hour == 12) hour = 0;
            else if (half.StartsWith('p') && hour < 12 || half.Length == 0 && hour is > 0 and < 8) hour += 12;
            return hour < 24 && minute < 60 ? new TimeOnly(hour, minute) : null;
        }
    }

    // ---------- Choosing ----------

    /// <summary>The lists for a question, and what has to be said besides them.</summary>
    /// <param name="peopleIn">The instructors a text names.</param>
    public Choice Choose(string question, IReadOnlySet<int> mentioned, IReadOnlyList<AssistantExchange> history, Func<string, IReadOnlySet<int>> peopleIn)
    {
        var before = history.Reverse().Select(e => (Question: FindCourses(e.Question, new HashSet<int>()), e)).ToList();
        IReadOnlySet<int> coursesBefore = before.Select(b => CoursesOf(b.Question.Courses, b.Question.Sections)).FirstOrDefault(c => c.Count > 0)
            ?? before.Select(b => { var a = FindCourses(b.e.Answer, new HashSet<int>()); return CoursesOf(a.Courses, a.Sections); }).FirstOrDefault(c => c.Count == 1) ?? new HashSet<int>();
        var named = FindCourses(question, coursesBefore);
        var wanted = Read(question, mentioned, named);
        var notes = new List<string>();
        notes.AddRange(named.ByTitle.Order().Select(id => $"{grid.Courses[id].Label} is the short name of the course {grid.Courses[id].Title}."));
        notes.AddRange(named.NotOffered.Order().Select(id => $"{grid.Courses[id].Label} has no sections in this term."));
        if (named.Missing.Count > 0) notes.Add($"This term has no section {string.Join(", ", named.Missing.Take(10))}.");
        if (Friday().IsMatch(question)) notes.Add("Friday is not a teaching day of the time grid.");

        if (wanted.Parts > 0)
        {
            // What the earlier messages name only decides which lines come first: "And on Monday?" (D-72).
            var earlier = before.Select(b => Read(b.e.Question, peopleIn(b.e.Question), b.Question)).FirstOrDefault(w => w.Parts > 0) ?? new Wanted();
            var people = (before.Count > 0 ? peopleIn(before[0].e.Answer) : new HashSet<int>()).Union(earlier.People).ToHashSet();
            bool Follows(Entry e) => e.InstructorId is { } i && people.Contains(i) || earlier.HasCourse && OfCourse(earlier, e) || e.HallId is { } h && earlier.Halls.Contains(h);
            return new(this, Requests(wanted, Follows), notes, Follows, people.Count > 0 || earlier.HasCourse || earlier.Halls.Count > 0);
        }
        if (before.Count == 0 || named.NotOffered.Count > 0 || !TimetableWord().IsMatch(question) || !PointsBack(question)) return new(this, [], notes, _ => false, false);

        // "And when do they teach?": the newest exchange that names something.
        foreach (var (inQuestion, e) in before)
        {
            var requests = new List<Request>();
            var asked = Read(e.Question, peopleIn(e.Question), inQuestion);
            if (wanted.NoInstructor) asked = asked with { NoInstructor = true };   // "Which of them have no instructor?"
            if (asked.Parts > 0) requests.AddRange(Requests(asked, _ => false));
            var others = wanted.NoInstructor ? [] : peopleIn(e.Answer).Except(asked.People).ToList();
            if (others.Count > MaxPeopleOfAnswer) notes.Add($"The earlier answer names {others.Count} instructors; timetable lists are given for {MaxPeopleOfAnswer} of them.");
            requests.AddRange(others.Take(MaxPeopleOfAnswer).SelectMany(id => Requests(new Wanted { People = new HashSet<int> { id } }, _ => false)));
            var inAnswer = FindCourses(e.Answer, new HashSet<int>()).Sections;
            if (inAnswer.Count > 0 && !wanted.NoInstructor) requests.Add(new("sections named in the earlier answer", Ordered(entries.Where(x => inAnswer.Contains(x.Section.Id)), byCourse: true, _ => false)));
            if (requests.Count > 0) return new(this, requests, notes, _ => false, false);
        }
        return new(this, [], notes, _ => false, false);
    }

    private HashSet<int> CoursesOf(IEnumerable<int> courses, IEnumerable<int> sections) => [.. courses, .. sections.Select(s => v.Context.Sections[s].CourseId)];

    private static bool PointsBack(string question) =>
        BackWord().IsMatch(ThisVersion().Replace(question, "")) || ShortQuestion().IsMatch(question);

    private static bool OfCourse(Wanted w, Entry e) => w.Courses.Contains(e.Course.Id) || w.Sections.Contains(e.Section.Id);

    private static bool Fits(Wanted w, Entry e) =>
        (w.People.Count == 0 || e.InstructorId is { } i && w.People.Contains(i))
        && (!w.HasCourse || OfCourse(w, e))
        && (w.Halls.Count == 0 || e.HallId is { } h && w.Halls.Contains(h))
        && (!w.HasTime || e.Cells.Any(c => (w.Days == TeachingDays.None || w.Days.HasFlag(c.Day)) && (w.Slots is null || w.Slots.Contains(c.Slot))))
        && (!w.Online || e.Course.IsOnline) && (!w.NotScheduled || e.Item is null) && (!w.OtherSchools || e.Course.IsPlaceholder)
        && (!w.Long || e.Course.MeetingSlots > 1) && (!w.NoInstructor || e.Item is not null && e.InstructorId is null && !e.Course.IsPlaceholder);   // as the evaluator counts them (FR-058)

    /// <summary>Everything in a question has to fit; a list for each person. If nothing fits, the answer is "none", with the lists of the single parts to explain it.</summary>
    private List<Request> Requests(Wanted w, Func<Entry, bool> first)
    {
        var all = w.People.Count > 0 ? w.People.Select(id => w with { People = new HashSet<int> { id } }).ToList() : [w];
        var requests = all.Select(x => Make(x, first)).ToList();
        if (w.Parts > 1 && requests.All(r => r.Entries.Count == 0))
        {
            requests.AddRange(w.People.Select(id => Make(new Wanted { People = new HashSet<int> { id } }, first)));
            if (w.HasCourse) requests.Add(Make(new Wanted { Courses = w.Courses, Sections = w.Sections }, first));
            if (w.Halls.Count > 0) requests.Add(Make(new Wanted { Halls = w.Halls }, first));
        }
        return requests;
    }

    private Request Make(Wanted w, Func<Entry, bool> first) => new(Describe(w), Ordered(entries.Where(e => Fits(w, e)), w.HasCourse, first));

    private static List<Entry> Ordered(IEnumerable<Entry> all, bool byCourse, Func<Entry, bool> first)
    {
        var sorted = all.OrderByDescending(first);
        if (!byCourse) sorted = sorted.ThenBy(e => e.Item?.Placement.PatternId).ThenBy(e => e.Item?.FirstSlot);
        return sorted.ThenBy(e => e.Course.Label, StringComparer.Ordinal).ThenBy(e => e.Section.Number).ToList();
    }

    private string Describe(Wanted w)
    {
        var courses = w.Courses.Select(id => v.Context.Courses[id].Label).Order(StringComparer.Ordinal)
            .Concat(w.Sections.Select(id => v.Context.Sections[id]).Select(s => $"{v.Context.Courses[s.CourseId].Label} {s.Number}").Order(StringComparer.Ordinal));
        var what = (w.Online ? "online " : "") + (w.NotScheduled ? "not scheduled " : "") + (w.Long ? "3-hour " : "") + "sections" + (w.OtherSchools ? " of other schools" : "");
        if (w.HasCourse) what += $" of {Or(courses)}";
        if (w.People.Count > 0) what += $" taught by {Or(w.People.Select(nameOf))}";
        if (w.Halls.Count > 0) what += $" in hall {Or(w.Halls.Select(h => grid.Halls[h].Code).Order(StringComparer.Ordinal))}";
        if (w.Days != TeachingDays.None) what += $" on {Or(DayNames.Where(d => w.Days.HasFlag(d.Day)).Select(d => d.Name))}";
        if (w.Slots is { Count: > 0 }) what += $" at {Or(w.Slots.Order().Select(s => Clock(s, s)))}";
        else if (w.Slots is not null) what += " at that time, which is outside the time grid";
        return w.NoInstructor ? $"{what} without an instructor" : what;
    }

    private static string Or(IEnumerable<string> all)
    {
        var list = all.ToList();
        return list.Count <= 8 ? string.Join(" or ", list) : $"{string.Join(", ", list.Take(8))} or {list.Count - 8} more";
    }

    // ---------- Writing ----------

    private string Clock(int first, int last) => string.Create(CultureInfo.InvariantCulture, $"{grid.Slots[first - 1].Start:HH\\:mm}–{grid.Slots[last - 1].End:HH\\:mm}");

    /// <summary>One section: days, clock times, hall and instructor. No seats, ranks or wishes of a person (NFR-015).</summary>
    private string Line(Entry e)
    {
        if (e.Item is not { } i) return $"{e.Name}: not scheduled.";
        bool InGrid(int slot) => slot >= 1 && slot <= grid.Slots.Count;
        var time = i.Pattern is null ? "days that don't exist in this term"
            : !InGrid(i.FirstSlot) || !InGrid(i.LastSlot) ? "a time outside the time grid"
            : $"{string.Join(" and ", i.Pattern.Cells(1, 1, null).Select(c => DayName(c.Day)))} {Clock(i.FirstSlot, i.LastSlot)}{(e.Course.MeetingSlots > 1 ? " (3-hour block)" : "")}";
        if (i is { Pattern: { IsBootcamp: true } p, Placement.SessionSlot: { } s } && InGrid(s)) time += $", and a 1-hour session on {DayName(p.SessionDay)} in the slot {Clock(s, s)}";
        var hall = e.Course.IsOnline ? "online" : e.HallId is { } h ? $"hall {grid.Halls[h].Code}" : "no hall";
        var who = e.Course.IsPlaceholder ? "taught by another school" : e.InstructorId is { } id ? nameOf(id) : "no instructor";
        return $"{e.Name}: {time}, {hall}, {who}.";
    }

    private static string DayName(TeachingDays day) => DayNames.Single(d => d.Day == day).Name;

    /// <summary>The chosen lists; nothing is written before <see cref="Write"/>.</summary>
    public sealed class Choice
    {
        private readonly AssistantTimetable table;
        private readonly IReadOnlyList<Request> requests;
        private readonly IReadOnlyList<string> notes;
        private readonly Func<Entry, bool> follows;
        private readonly bool hasEarlier;

        /// <summary>Room that <see cref="Write"/> keeps free while it works: for a note on lists left out and for a longer head.</summary>
        public const int Spare = 150;

        internal Choice(AssistantTimetable table, IReadOnlyList<Request> requests, IReadOnlyList<string> notes, Func<Entry, bool> follows, bool hasEarlier) =>
            (this.table, this.requests, this.notes, this.follows, this.hasEarlier) = (table, requests, notes, follows, hasEarlier);

        /// <summary>The facts in at most <paramref name="room"/> characters, with <paramref name="perLine"/> more for each line.</summary>
        public IReadOnlyList<string> Write(int room, int perLine)
        {
            var facts = new List<string>();
            var shownBefore = new HashSet<Entry>();
            bool Add(string line)
            {
                if (line.Length + perLine > room) return false;
                facts.Add(line);
                room -= line.Length + perLine;
                return true;
            }
            string LeftOut(int n) => $"Timetable: {n} more list{(n == 1 ? " was" : "s were")} left out, because there was no room.";
            var leftOut = 0;
            if (requests.Count > 0) room -= LeftOut(requests.Count).Length + perLine;
            foreach (var note in notes) Add(note);
            foreach (var r in requests)
            {
                // The head is written last, when the number of lines is known; its room is kept free.
                var total = r.Entries.Count;
                var above = r.Entries.Count(shownBefore.Contains);
                var both = hasEarlier ? r.Entries.Count(follows) : 0;
                string Head(int shown) => total == 0 ? $"Timetable: this version has 0 {r.What}."
                    : $"Timetable: {shown} of {total} {r.What} are shown{(shown < total ? ". This list was shortened" : "")}."
                        + (above > 0 ? $" Already listed above: {above}." : "")
                        + (hasEarlier && both < total ? $" {both} of the {total} have an instructor, a course or a hall of the earlier messages{(both > 0 ? "; they come first" : "")}." : "");
                var head = Head(0).Length + 30 + perLine;
                if (head > room) { leftOut++; continue; }
                room -= head;
                var (at, shown) = (facts.Count, 0);
                foreach (var e in r.Entries)
                {
                    if (!shownBefore.Contains(e) && !Add(table.Line(e))) break;
                    shownBefore.Add(e);
                    shown++;
                }
                var text = Head(shown);
                facts.Insert(at, text);
                room += head - text.Length - perLine;
            }
            if (leftOut > 0 && room >= 0) facts.Add(LeftOut(leftOut));
            return facts;
        }
    }

    /// <summary>"OS 3", "OS section 3", "OS 3 and 4", but not "OS 10:00" or "OS 3 sections".</summary>
    [GeneratedRegex(@"\G\s*(?:(?:sections?|sec\.?|no\.?|number|#)\s*)?(?<n>\d{1,2})(?![\d:]|\.\d|\s*(?:sections|students|hours?|days|am|pm)\b)(?:\s*(?:,|and|or|/)\s*(?<n>\d{1,2})(?![\d:]|\.\d|\s*(?:sections|students|hours?|days|am|pm)\b))*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SectionAfter();

    [GeneratedRegex(@"\bsections?\s+(?:no\.?\s*|number\s+|#)?(?<n>\d{1,2})(?![\d:]|\.\d)(?:\s*(?:,|and|or|/)\s*(?<n>\d{1,2})(?![\d:]|\.\d))*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnySection();

    [GeneratedRegex(@"(?:\b(?<word>at|after|before|between|from|until)\s+)?(?<![\d:.])(?<h>\d{1,2})(?![\d])(?:(?::(?<m>\d{2})|\.(?<m>00|30))(?!\d))?(?:\s*(?<half>[ap]\.?m\b))?(?![:%]|\.\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ClockTime();

    [GeneratedRegex(@"^\s*(?:$|[?.,!;)]|o'?clock\b|(?:and|or|on|in|to|until)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EndsThere();

    [GeneratedRegex(@"\bslots?\s+(?:no\.?\s*|number\s+)?(\d)\b(?!:)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SlotNumber();
    [GeneratedRegex(@"\boverflow\s+(?:time\s+)?slot\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OverflowSlot();
    [GeneratedRegex(@"\b(?:last|latest)\s+(?:time\s+)?slot\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LastSlot();
    [GeneratedRegex(@"\b(?:first|earliest)\s+(?:time\s+)?slot\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FirstSlot();
    [GeneratedRegex(@"\bfridays?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Friday();

    [GeneratedRegex(@"\b(?:teach\w*|taught|when|where|halls?|rooms?|days?|times?|schedul\w*|timetable|slots?|sections?|courses?|class(?:es)?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TimetableWord();
    [GeneratedRegex(@"\b(?:they|them|their|theirs|he|him|his|she|her|hers|it|its|this|that|these|those|there|else|same)\b|^\s*(?:and|what about|how about)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BackWord();
    /// <summary>"Where?", "When exactly?", "Which hall?"</summary>
    [GeneratedRegex(@"^\s*(?:when|where|which|what)(?:\s+[a-z]+)?\s*\??\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ShortQuestion();
    /// <summary>The version itself, not something in the earlier messages.</summary>
    [GeneratedRegex(@"\b(?:this|that) (?:version|timetable|term|draft)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ThisVersion();
}
