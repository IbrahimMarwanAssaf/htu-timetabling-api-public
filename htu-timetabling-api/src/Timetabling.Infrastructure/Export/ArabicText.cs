using System.Text;

namespace Timetabling.Infrastructure.Export;

/// <summary>
/// Makes Arabic text readable in the PDF export. PDFsharp draws characters one after the other from left to right, so
/// Arabic letters would stand apart and in the wrong order. This class joins them (Unicode's Arabic Presentation Forms-B,
/// which the embedded font has) and puts them in the order they are drawn. Vowel marks are left out. Letters outside
/// standard Arabic (Persian, Urdu) are drawn, but not joined. Text without Arabic is returned unchanged.
/// </summary>
internal static class ArabicText
{
    /// <summary>Letters U+0621…U+064A: first presentation form (isolated, then final, initial, medial) and how many forms exist.</summary>
    private static readonly Dictionary<char, (char First, int Forms)> Letters = BuildLetters();

    private static Dictionary<char, (char, int)> BuildLetters()
    {
        var letters = new Dictionary<char, (char, int)>();
        var form = 0xFE80;
        for (var c = 0x0621; c <= 0x064A; c++)
        {
            if (c is > 0x063A and < 0x0641) continue;   // no letters of standard Arabic here
            var forms = c == 0x0621 ? 1
                : c is 0x0626 or 0x0628 or (>= 0x062A and <= 0x062E) or (>= 0x0633 and <= 0x0647) or 0x064A ? 4 : 2;
            letters[(char)c] = ((char)form, forms);
            form += forms;
        }
        return letters;
    }

    private const char Tatweel = '\u0640', Lam = '\u0644';

    private static bool IsArabic(char c) => c is ((>= '\u0600' and <= '\u06FF') or (>= '\u0750' and <= '\u077F')) && !char.IsDigit(c);
    private static bool IsMark(char c) => c is (>= '\u064B' and <= '\u065F') or '\u0670';
    private static bool JoinsNext(char c) => c == Tatweel || (Letters.TryGetValue(c, out var l) && l.Forms == 4);
    private static bool JoinsPrevious(char c) => c == Tatweel || (Letters.TryGetValue(c, out var l) && l.Forms > 1);

    public static string ForDrawing(string text)
    {
        if (!text.Any(IsArabic)) return text;
        text = string.Concat(text.Where(c => !IsMark(c)));
        var result = new StringBuilder();
        for (var i = 0; i < text.Length;)
        {
            if (!IsArabic(text[i])) { result.Append(text[i++]); continue; }
            // A right-to-left run: up to the last Arabic letter or digit before a Latin letter.
            var end = i;
            for (var j = i; j < text.Length && (IsArabic(text[j]) || !char.IsLetter(text[j])); j++)
                if (IsArabic(text[j]) || char.IsDigit(text[j])) end = j;
            // A bracket opened inside the run belongs to it.
            if (end + 1 < text.Length && text[end + 1] == ')' && text[i..(end + 1)].Contains('(')) end++;
            result.Append(Reverse(Join(text[i..(end + 1)])));
            i = end + 1;
        }
        return result.ToString();
    }

    private static string Join(string run)
    {
        var joined = new StringBuilder();
        for (var i = 0; i < run.Length; i++)
        {
            var c = run[i];
            if (!Letters.TryGetValue(c, out var letter)) { joined.Append(c); continue; }
            var before = i > 0 && JoinsNext(run[i - 1]) && JoinsPrevious(c);
            // Lam followed by alef is always written as one letter.
            if (c == Lam && i + 1 < run.Length && run[i + 1] is '\u0622' or '\u0623' or '\u0625' or '\u0627')
            {
                var ligature = run[i + 1] switch { '\u0622' => 0xFEF5, '\u0623' => 0xFEF7, '\u0625' => 0xFEF9, _ => 0xFEFB };
                joined.Append((char)(ligature + (before ? 1 : 0)));
                i++;
                continue;
            }
            var after = letter.Forms == 4 && i + 1 < run.Length && JoinsPrevious(run[i + 1]);
            joined.Append((char)(letter.First + (after ? before ? 3 : 2 : before ? 1 : 0)));
        }
        return joined.ToString();
    }

    /// <summary>Right to left, but a number keeps its order and brackets are mirrored.</summary>
    private static string Reverse(string run)
    {
        var result = new StringBuilder();
        for (var i = run.Length - 1; i >= 0; i--)
        {
            if (!char.IsDigit(run[i])) { result.Append(run[i] switch { '(' => ')', ')' => '(', var c => c }); continue; }
            var end = i;
            while (i > 0 && (char.IsDigit(run[i - 1]) || (run[i - 1] is '.' or ':' && i > 1 && char.IsDigit(run[i - 2])))) i--;
            result.Append(run, i, end - i + 1);
        }
        return result.ToString();
    }
}
