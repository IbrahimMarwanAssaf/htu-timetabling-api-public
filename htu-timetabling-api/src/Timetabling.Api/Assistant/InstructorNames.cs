using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Timetabling.Api.Assistant;

/// <summary>An instructor as the name protection knows them: the name and every alias (FR-051).</summary>
public sealed record KnownInstructor(int Id, string Name, IReadOnlyList<string> Aliases);

/// <summary>
/// Replaces instructor names by codes before text leaves the server and puts them back in the answer (D-70, NFR-015).
/// One object serves one question: the codes are drawn again each time, so neither the number of a code nor two
/// questions together tell who somebody is. In doubt a word counts as a name.
/// </summary>
public sealed partial class InstructorNames
{
    public const string Shared = "[a name shared by several instructors]";
    public const string Removed = "[removed]";
    public const string Email = "[e-mail removed]";
    public const string Account = "[account removed]";
    public const string Number = "[number removed]";

    /// <summary>With more possible people than this, the text says only that the name is shared.</summary>
    private const int MaxCandidates = 4;
    /// <summary>Words of at least this length may be one letter off ("Ahmed" for "Ahmad") and still count as the name.</summary>
    private const int NearLength = 5;

    /// <summary>Titles and name particles: part of a full name, but alone they are not a name.</summary>
    private static readonly HashSet<string> NotAName =
        ["al", "el", "abu", "abo", "bin", "ben", "ibn", "bint", "dr", "mr", "mrs", "ms", "miss", "prof", "eng", "engr", "doctor", "professor"];

    private readonly Dictionary<int, string> codes = [];
    private readonly Dictionary<string, string> namesByNumber = [];
    private readonly Dictionary<string, HashSet<int>> names = [];
    private readonly Dictionary<string, HashSet<int>> namesAndAliases = [];
    private readonly Dictionary<string, HashSet<int>> parts = [];
    /// <summary>Words already compared letter by letter; an earlier answer repeats many.</summary>
    private readonly Dictionary<string, HashSet<int>> nearParts = [];
    private readonly int longest = 1;
    private readonly List<string> accounts;

    /// <param name="instructors">All instructors, deactivated ones included.</param>
    /// <param name="accountNames">User names of the accounts; they are taken out of the question.</param>
    public InstructorNames(IEnumerable<KnownInstructor> instructors, IEnumerable<string> accountNames)
    {
        accounts = accountNames.Select(Clean).Where(a => a.Length > 1).OrderByDescending(a => a.Length).ToList();
        var people = instructors.ToArray();
        RandomNumberGenerator.Shuffle<KnownInstructor>(people);
        var digits = Math.Max(2, people.Length.ToString(CultureInfo.InvariantCulture).Length);
        for (var n = 0; n < people.Length; n++)
        {
            var (id, name, aliases) = people[n];
            var number = (n + 1).ToString($"D{digits}", CultureInfo.InvariantCulture);
            codes[id] = $"Instructor {number}";
            namesByNumber[number.TrimStart('0')] = name;
            AddForm(name, id, isName: true);
            foreach (var alias in aliases) AddForm(alias, id, isName: false);
            longest = Math.Max(longest, aliases.Prepend(name).Max(f => Split(Clean(f)).Count));
        }
    }

    private void AddForm(string form, int id, bool isName)
    {
        var words = Split(Clean(form)).Select(w => w.Normal).ToList();
        if (words.Count == 0 || words is [{ Length: 1 }]) return;   // one letter is no name: "S" would hit hall S-212
        var key = string.Join(' ', words);
        if (isName) Add(names, key, id);
        Add(namesAndAliases, key, id);
        foreach (var w in words.Where(CanStandAlone))
        {
            Add(parts, w, id);
            // "Aldemonary" is also typed "Demonary".
            if (w.Length >= 6 && (w.StartsWith("al", StringComparison.Ordinal) || w.StartsWith("el", StringComparison.Ordinal))) Add(parts, w[2..], id);
        }
        // "O'Brackett" is also typed "Brackett".
        foreach (var piece in Split(Clean(form)).Where(w => w.Raw.Contains('\'')).SelectMany(w => w.Raw.ToLowerInvariant().Split('\'')).Where(CanStandAlone)) Add(parts, piece, id);
        // Written without the space or hyphen: "aldemonary", "zorvanquillbeck".
        for (var from = 0; from < words.Count; from++)
            for (var count = 2; from + count <= words.Count; count++)
                if (words.Skip(from).Take(count).Any(CanStandAlone)) Add(parts, string.Concat(words.Skip(from).Take(count)), id);
    }

    private static bool CanStandAlone(string word) => word.Length > 1 && !NotAName.Contains(word);

    /// <summary>
    /// A fact without names. The server writes facts with full names only, so a full name becomes its code. Any other
    /// word that is also part of a name is an ordinary word by chance; it is taken out, because a code would be wrong.
    /// </summary>
    public string HideInFact(string fact, IReadOnlySet<string> fixedWords) =>
        Replace(WithoutEmails(Clean(fact)), (text, words, i) =>
        {
            if (FullName(names, text, words, i) is { } full) return (Codes(full.Ids), full.Count);
            return PartOf(words[i]) is not null && !fixedWords.Contains(words[i].Normal) ? (Removed, 1) : null;
        });

    /// <summary>
    /// A question, or an earlier question or answer (D-72), without names: full names, aliases, a first or last name alone, in any case and spacing, and
    /// words with one typing mistake in a name unless they are in <paramref name="ordinaryWords"/>. E-mail addresses, account names
    /// and long numbers are taken out, and so is a code in the text: it was typed or comes from an older request, so it
    /// would mean a random person of this one.
    /// </summary>
    public string HideInQuestion(string question, IReadOnlySet<string> ordinaryWords)
    {
        var text = LongNumber().Replace(WithoutEmails(Clean(question)), Number);
        text = AnyCode().Replace(text, $"Instructor {Removed}");
        foreach (var account in accounts)
            text = Regex.Replace(text, $@"(?<![\p{{L}}\d]){Regex.Escape(account)}(?![\p{{L}}\d])", Account, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return Replace(text, (t, words, i) => Person(t, words, i, ordinaryWords) is { } p ? (Codes(p.Ids), p.Count) : null);
    }

    /// <summary>The instructors a question names, if a name fits only a few.</summary>
    public IReadOnlySet<int> Mentioned(string question, IReadOnlySet<string> ordinaryWords)
    {
        var found = new HashSet<int>();
        Replace(WithoutEmails(Clean(question)), (t, words, i) =>
        {
            if (Person(t, words, i, ordinaryWords) is not { } p) return null;
            if (p.Ids.Count <= MaxCandidates) found.UnionWith(p.Ids);
            return ("", p.Count);
        });
        return found;
    }

    /// <summary>
    /// The last check before sending: whether the text still holds an e-mail address, a name, an alias or a part of
    /// one. Words of the fixed instructions don't count as a name on their own.
    /// </summary>
    public bool FindsNameOrEmail(string text, IReadOnlySet<string> fixedWords)
    {
        text = Clean(text);
        if (text.Contains('@')) return true;
        var words = Split(text);
        for (var i = 0; i < words.Count; i++)
        {
            var ordinary = fixedWords.Contains(words[i].Normal);
            if (FullName(namesAndAliases, text, words, i) is { } full && (full.Count > 1 || !ordinary)) return true;
            if (PartOf(words[i]) is not null && !ordinary) return true;
        }
        return false;
    }

    /// <summary>Puts the names back in an answer. A code that was never given stays as it is.</summary>
    public string Restore(string answer)
    {
        string NameOr(string digits, string otherwise) => namesByNumber.GetValueOrDefault(digits.TrimStart('0'), otherwise);
        // "Instructors 03, 07 and 11": the instructions ask for complete codes, but a model may still write this.
        answer = CodeList().Replace(answer, m => Digits().Replace(m.Groups[1].Value, d => NameOr(d.Value, $"Instructor {d.Value}")));
        return Code().Replace(answer, m => NameOr(m.Groups[1].Value, m.Value));
    }

    /// <summary>The words of a text in the form used for comparing.</summary>
    public static IReadOnlySet<string> Words(string text) => Split(Clean(text)).Select(w => w.Normal).ToHashSet();

    /// <summary>
    /// Plain letters: no accents, no invisible or control characters, one kind of apostrophe, single spaces. So
    /// "Zórvan", full-width letters or a hidden character inside a name can't slip through.
    /// </summary>
    public static string Clean(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var c in text.Replace('\u00B4', '\'').Normalize(NormalizationForm.FormKD))
        {
            var kind = char.GetUnicodeCategory(c);
            if (c is '\u2018' or '\u2019' or '\u201B' or '\u02BC' or '\u02BB' or '\u2032' or '`') result.Append('\'');
            else if (char.IsWhiteSpace(c) || kind == UnicodeCategory.Control)
            {
                if (result.Length > 0 && result[^1] != ' ') result.Append(' ');
            }
            else if (kind is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)) result.Append(c);
        }
        return result.ToString().Trim();
    }

    // ---------- Finding names ----------

    private sealed record Word(int Start, int End, string Raw)
    {
        public string Normal { get; } = Raw.Replace("'", "").ToLowerInvariant();
    }

    private readonly record struct Match(HashSet<int> Ids, int Count);

    private static List<Word> Split(string text) => WordPattern().Matches(text).Select(m => new Word(m.Index, m.Index + m.Length, m.Value)).ToList();

    private static void Add(Dictionary<string, HashSet<int>> index, string key, int id)
    {
        if (!index.TryGetValue(key, out var ids)) index[key] = ids = [];
        ids.Add(id);
    }

    /// <summary>Two words belong together when only spaces, hyphens, dots or the like are between them.</summary>
    private static bool Together(string text, Word a, Word b) => text.AsSpan(a.End, b.Start - a.End).IndexOfAnyExcept(" -._'\u2010") < 0;

    /// <summary>The longest full name that starts at word <paramref name="i"/>.</summary>
    private Match? FullName(Dictionary<string, HashSet<int>> index, string text, List<Word> words, int i)
    {
        Match? found = null;
        var key = "";
        for (var n = 0; n < longest && i + n < words.Count; n++)
        {
            if (n > 0 && !Together(text, words[i + n - 1], words[i + n])) break;
            key = n == 0 ? words[i].Normal : $"{key} {words[i + n].Normal}";
            if (index.TryGetValue(key, out var ids)) found = new(ids, n + 1);
        }
        return found;
    }

    private HashSet<int>? PartOf(Word word)
    {
        if (parts.TryGetValue(word.Normal, out var ids)) return ids;
        // "Zorvan's", "Quillbecks"
        var endsInS = word.Normal.EndsWith('s') && (word.Normal.Length >= NearLength || word.Raw.EndsWith("'s", StringComparison.OrdinalIgnoreCase));
        return endsInS ? parts.GetValueOrDefault(word.Normal[..^1]) : null;
    }

    private HashSet<int>? PartOrNear(Word word, IReadOnlySet<string> ordinaryWords)
    {
        if (PartOf(word) is { } ids) return ids;
        if (word.Normal.Length < NearLength || ordinaryWords.Contains(word.Normal)) return null;
        if (!nearParts.TryGetValue(word.Normal, out var near))
            nearParts[word.Normal] = near = parts.Where(p => p.Key.Length >= NearLength && OneLetterOff(p.Key, word.Normal)).SelectMany(p => p.Value).ToHashSet();
        return near.Count > 0 ? near : null;
    }

    /// <summary>Who is named at word <paramref name="i"/> of a question: a full name or alias, or a run of name parts that fit the same people.</summary>
    private Match? Person(string text, List<Word> words, int i, IReadOnlySet<string> ordinaryWords)
    {
        var full = FullName(namesAndAliases, text, words, i);
        if (full is { Count: > 1 }) return full;
        if (PartOrNear(words[i], ordinaryWords) is not { } first) return full;
        var people = full is { } one ? first.Union(one.Ids).ToHashSet() : first;
        var count = 1;
        for (var j = i + 1; j < words.Count && Together(text, words[j - 1], words[j]); j++)
        {
            if (NotAName.Contains(words[j].Normal)) continue;
            if (PartOrNear(words[j], ordinaryWords) is not { } next) break;
            var both = people.Intersect(next).ToHashSet();
            if (both.Count == 0) break;
            (people, count) = (both, j - i + 1);
        }
        return new(people, count);
    }

    private string Codes(HashSet<int> ids) =>
        ids.Count > MaxCandidates ? Shared : string.Join(" or ", ids.Select(id => codes[id]).Order(StringComparer.Ordinal));

    /// <summary>Replaces words. A digit that touches a name gets a space, or "Zorvan7" would become the code of somebody else.</summary>
    private static string Replace(string text, Func<string, List<Word>, int, (string New, int Count)?> replacement)
    {
        var words = Split(text);
        var result = new StringBuilder(text.Length);
        var copied = 0;
        for (var i = 0; i < words.Count;)
        {
            if (replacement(text, words, i) is not { } r) { i++; continue; }
            result.Append(text, copied, words[i].Start - copied);
            if (result.Length > 0 && char.IsDigit(result[^1])) result.Append(' ');
            result.Append(r.New);
            copied = words[i + r.Count - 1].End;
            if (copied < text.Length && char.IsDigit(text[copied])) result.Append(' ');
            i += r.Count;
        }
        return result.Append(text, copied, text.Length - copied).ToString();
    }

    private static string WithoutEmails(string text) => EmailPattern().Replace(text, Email).Replace("@", " ");

    /// <summary>One letter replaced, added or missing, or two neighbours swapped.</summary>
    private static bool OneLetterOff(string a, string b)
    {
        if (a == b) return true;
        if (a.Length < b.Length) (a, b) = (b, a);
        if (a.Length - b.Length > 1) return false;
        var start = 0;
        while (start < b.Length && a[start] == b[start]) start++;
        if (a.Length == b.Length && start + 1 < a.Length && a[start] == b[start + 1] && a[start + 1] == b[start]
            && a.AsSpan(start + 2).SequenceEqual(b.AsSpan(start + 2))) return true;
        return a.AsSpan(start + 1).SequenceEqual(a.Length == b.Length ? b.AsSpan(start + 1) : b.AsSpan(start));
    }

    [GeneratedRegex(@"\p{L}+(?:'\p{L}+)*")]
    private static partial Regex WordPattern();

    /// <summary>Starts only at the start of a word; otherwise one endless word would take very long.</summary>
    [GeneratedRegex(@"(?<![^\s@])[^\s@]+\s*@\s*[^\s@]+")]
    private static partial Regex EmailPattern();

    /// <summary>Seven digits or more, or a phone number written in groups: "079 123 4567", "+962 79 123 4567".</summary>
    [GeneratedRegex(@"\d{7,}|(?:\+|(?<!\d)0)\d(?:[ \-()]{0,2}\d){7,}")]
    private static partial Regex LongNumber();

    [GeneratedRegex(@"\bInstructor[\s\-_\u2010-―]*(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Code();

    /// <summary>
    /// "Instructor 07", "Instructor: 07", "Instructor no. 7", "Instructor 03/11", "Instructors 03, 07 and 11". After one
    /// instructor, a number behind a comma or hyphen that counts something stays: "Instructor 03, 4 sections". So do
    /// the counts of three of our own facts: "sections without an instructor: 5", "double bookings of instructors: 0" and the HC-010 line.
    /// </summary>
    [GeneratedRegex(@"(?!(?<=\bwithout an )instructor:|(?<=\bsections and courses per )instructor\):|(?<=\bdouble bookings of )instructors:)Instructor(?:s(?:[^\p{L}\d]{0,6}(?:numbers?|nos?|nr)\b)?[^\p{L}\d]{0,6}\d+(?:(?:[^\p{L}\d]{1,4}(?:(?:and|or|to)\b[^\p{L}\d]{1,4})?)\d+)*"
        + @"|(?:[^\p{L}\d]{0,6}(?:number|no|nr)\b)?[^\p{L}\d]{0,6}\d+(?:(?:\s*[/&+]\s*|\s+(?:and|or|to)\s+)\d+|[^\p{L}\d]{1,4}(?:0\d+|\d+(?!\d|\s*\p{L})))*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnyCode();

    [GeneratedRegex(@"\bInstructors\s+(\d{2,}(?:(?:\s*,\s*(?:and\s+|or\s+)?|\s+and\s+|\s+or\s+|\s*&\s*)\d{2,}\b)*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CodeList();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();
}
