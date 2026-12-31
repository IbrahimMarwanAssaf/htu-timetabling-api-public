namespace Timetabling.Api.Assistant;

/// <summary>
/// The earlier messages of a conversation (D-72). The browser sends them, so they are as untrusted as the question, and
/// they hold real names, because the server put those back into its answers.
/// </summary>
public static class AssistantHistory
{
    /// <summary>End of an answer that was cut.</summary>
    public const string Cut = "... [shortened]";

    /// <summary>An older exchange with less room than this for its answer is left out.</summary>
    private const int MinAnswer = 100;
    /// <summary>An answer can name everybody; only the first ones of the newest messages steer the choice of facts.</summary>
    private const int MaxMentioned = 10;

    /// <summary>
    /// Without the exchanges in which a name could not be recognised, because it may be in other letters. The new
    /// question is still answered (NFR-015).
    /// </summary>
    public static IReadOnlyList<AssistantExchange> Usable(IReadOnlyList<AssistantExchange> history) =>
        history.Where(e => !AssistantService.HasOtherLetters(e.Question) && !AssistantService.HasOtherLetters(e.Answer)).ToList();

    /// <summary>The instructors the earlier messages name, newest message first, without <paramref name="except"/>.</summary>
    public static IReadOnlyList<int> Mentioned(IReadOnlyList<AssistantExchange> history, InstructorNames names, IReadOnlySet<int> except) =>
        history.Reverse().SelectMany(e => names.Mentioned(e.Question, AssistantPrompt.FixedWords).Concat(names.Mentioned(e.Answer, AssistantPrompt.FixedWords)))
            .Distinct().Where(id => !except.Contains(id)).Take(MaxMentioned).ToList();

    /// <summary>
    /// Cuts the history to <paramref name="maxCharacters"/>: the newest exchange first, older ones as far as they fit. Only
    /// for text that is already without names: half a name could no longer be recognised.
    /// </summary>
    public static IReadOnlyList<AssistantExchange> Shorten(IReadOnlyList<AssistantExchange> withoutNames, int maxCharacters)
    {
        var kept = new List<AssistantExchange>();
        var left = maxCharacters;
        foreach (var e in withoutNames.Reverse())
        {
            // Codes are longer than short names, so even a question can outgrow the limit. The newest one is cut, not lost.
            var question = kept.Count == 0 && e.Question.Length > maxCharacters / 2 && maxCharacters >= 2 * MinAnswer
                ? CutAt(e.Question, maxCharacters / 2 - Cut.Length - 1) : e.Question;
            var room = left - question.Length;
            if (room < Math.Min(MinAnswer, e.Answer.Length)) break;
            var answer = e.Answer.Length <= room ? e.Answer : CutAt(e.Answer, room - Cut.Length - 1);
            kept.Insert(0, new(question, answer));
            left = room - answer.Length;
        }
        return kept;
    }

    /// <summary>Cuts between two words, but never inside "[removed]" and the like or between "Instructor" and its number.</summary>
    private static string CutAt(string text, int length)
    {
        var end = text.LastIndexOf(' ', length);
        var start = end < 0 ? "" : text[..end].TrimEnd();
        var open = start.LastIndexOf('[');
        if (open >= 0 && start.Length - open <= InstructorNames.Shared.Length && !start[open..].Contains(']')) start = start[..open].TrimEnd();
        if (start.EndsWith("Instructor", StringComparison.OrdinalIgnoreCase)) start = start[..^"Instructor".Length].TrimEnd();
        return $"{start} {Cut}".TrimStart();
    }
}
