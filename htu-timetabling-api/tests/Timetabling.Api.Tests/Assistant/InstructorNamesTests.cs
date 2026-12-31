using Timetabling.Api.Assistant;

namespace Timetabling.Api.Tests.Assistant;

/// <summary>Names out, codes in, names back (NFR-015, D-70). All people are invented.</summary>
public sealed class InstructorNamesTests
{
    private static readonly KnownInstructor[] People =
    [
        new(11, "Dr. Zorvan Quillbeck", ["Z. Quillbeck", "Quilly"]),
        new(12, "Zorvan Al-Demonary", []),
        new(13, "Mirelda O'Brackett", ["Mirelda Aldemopoulos"]),
        new(14, "Netta Sampelworth", []),
    ];
    private static readonly IReadOnlySet<string> Fixed = AssistantPrompt.FixedWords;

    private readonly InstructorNames names = new(People, ["quill.account", "nettas77"]);

    /// <summary>The code of one person, found through the full name.</summary>
    private string Code(int id) => names.HideInFact(People.Single(p => p.Id == id).Name, Fixed);

    [Theory]
    [InlineData("What does Zorvan Quillbeck teach?", 11)]
    [InlineData("What does ZORVAN   quillBECK teach?", 11)]
    [InlineData("What does Dr. Zorvan\tQuillbeck's plan look like?", 11)]
    [InlineData("What does Zorvan-Quillbeck teach?", 11)]
    [InlineData("What does Zorvan_Quillbeck2 teach?", 11)]
    [InlineData("What does zorvanquillbeck teach?", 11)]
    [InlineData("Is quillbeck's load high?", 11)]
    [InlineData("Is Quillbeck, for example, free?", 11)]
    [InlineData("Is Quilly free?", 11)]
    [InlineData("Is Quilbeck free?", 11)]                  // one letter missing
    [InlineData("Is Quillbekc free?", 11)]                 // two letters swapped
    [InlineData("Is Qu\u200Billbeck free?", 11)]           // a hidden character
    [InlineData("Is Q\u00FAillbeck free?", 11)]            // an accent
    [InlineData("Is \uFF31uillbeck free?", 11)]            // a full-width letter
    [InlineData("Is Al Demonary free?", 12)]
    [InlineData("Is aldemonary free?", 12)]
    [InlineData("Is Demonary free?", 12)]
    [InlineData("Is Zorvan Al-Demonary free?", 12)]
    [InlineData("Is OBrackett free?", 13)]
    [InlineData("Is O\u2019Brackett free?", 13)]
    [InlineData("Is Brackett's load high?", 13)]           // the part after an apostrophe, alone
    [InlineData("Is O Brackett free?", 13)]
    [InlineData("Is Brakcett free?", 13)]
    [InlineData("Is Mirelda free?", 13)]
    [InlineData("Is Demopoulos free?", 13)]
    [InlineData("IS NETTA FREE?", 14)]
    public void A_name_in_a_question_becomes_the_code(string question, int id)
    {
        var hidden = names.HideInQuestion(question, Fixed);

        Assert.Contains(Code(id), hidden);
        Assert.False(names.FindsNameOrEmail(hidden, Fixed), hidden);
        foreach (var part in new[] { "orvan", "illbeck", "emon", "irelda", "rackett", "rakcett", "etta", "ampel", "uilly" })
            Assert.DoesNotContain(part, hidden, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([id], names.Mentioned(question, Fixed));
    }

    [Fact]
    public void A_name_of_two_people_gives_both_codes_and_a_common_one_only_says_it_is_shared()
    {
        var both = new[] { Code(11), Code(12) }.Order(StringComparer.Ordinal);
        Assert.Equal($"Is {string.Join(" or ", both)} free?", names.HideInQuestion("Is Zorvan free?", Fixed));

        var many = new InstructorNames(Enumerable.Range(1, 6).Select(i => new KnownInstructor(i, $"Zorvan Sample{(char)('a' + i)}x", [])), []);
        Assert.Equal($"Is {InstructorNames.Shared} free?", many.HideInQuestion("Is Zorvan free?", Fixed));
        Assert.Empty(many.Mentioned("Is Zorvan free?", Fixed));
    }

    [Fact]
    public void Emails_accounts_long_numbers_and_typed_codes_are_taken_out()
    {
        var hidden = names.HideInQuestion("Ask someone@example.test or x @ example.test, account quill.account or NettaS77, number 20231234, Instructor 3, hall S-212", Fixed);
        Assert.Equal($"Ask {InstructorNames.Email} or {InstructorNames.Email} account {InstructorNames.Account} or {InstructorNames.Account}, number {InstructorNames.Number}, "
            + $"Instructor {InstructorNames.Removed}, hall S-212", hidden);
        Assert.False(names.FindsNameOrEmail(hidden, Fixed));
    }

    /// <summary>Codes in an earlier answer come from an older request and mean somebody else now (D-72).</summary>
    [Theory]
    [InlineData("Instructor 02 is busy", "Instructor [removed] is busy")]
    [InlineData("instructor-2, 4 sections", "Instructor [removed], 4 sections")]
    [InlineData("Instructors 01, 02 and 03 are busy", "Instructor [removed] are busy")]
    [InlineData("Instructors 1 & 2", "Instructor [removed]")]
    [InlineData("Instructor 01/02 or Instructor 04", "Instructor [removed] or Instructor [removed]")]
    [InlineData("In\u200Bstructor\u202F01", "Instructor [removed]")]
    [InlineData("Instructor01", "Instructor [removed]")]
    [InlineData("Instructor: 07", "Instructor [removed]")]
    [InlineData("Instructor no. 7 is", "Instructor [removed] is")]
    [InlineData("Instructor number 07", "Instructor [removed]")]
    [InlineData("Instructor (07)", "Instructor [removed])")]
    [InlineData("Instructor.07", "Instructor [removed]")]
    [InlineData("Instructors: 03, 07", "Instructor [removed]")]
    [InlineData("Instructors 03-07 are", "Instructor [removed] are")]
    [InlineData("Instructor 03 and 07 are", "Instructor [removed] are")]
    [InlineData("Instructor 03 to 07", "Instructor [removed]")]
    [InlineData("Instructor 03 + 07", "Instructor [removed]")]
    [InlineData("Instructor 03, 07", "Instructor [removed]")]
    [InlineData("Instructor 03, 12 sections", "Instructor [removed], 12 sections")]
    [InlineData("A5, sections without an instructor: 12; A2, double bookings of instructors: 0; load of instructors: 03", "A5, sections without an instructor: 12; A2, double bookings of instructors: 0; load of Instructor [removed]")]
    [InlineData("HC-010 (maximum sections and courses per instructor): 7; per Instructor: 07", "HC-010 (maximum sections and courses per instructor): 7; per Instructor [removed]")]
    [InlineData("The instructor has 3 sections", "The instructor has 3 sections")]
    public void A_code_in_a_text_is_taken_out(string text, string expected) => Assert.Equal(expected, names.HideInQuestion(text, Fixed));

    [Theory]
    [InlineData("Call 079 123 4567 now")]
    [InlineData("Call +962 79 123 4567 now")]
    [InlineData("Call 0791234567 now")]
    public void Phone_numbers_are_taken_out(string text) => Assert.Equal($"Call {InstructorNames.Number} now", names.HideInQuestion(text, Fixed));

    /// <summary>"Instructor 07" and a 7 must not become "Instructor 077".</summary>
    [Fact]
    public void A_digit_next_to_a_name_does_not_change_the_code()
    {
        Assert.Equal($"Is 7 {Code(14)} 7 free?", names.HideInQuestion("Is 7Netta7 free?", Fixed));
        Assert.Equal("Is 7 Netta Sampelworth 7 free?", names.Restore(names.HideInQuestion("Is 7Netta7 free?", Fixed)));
    }

    /// <summary>The longest answers the server takes, made to be slow: far below a second each, with room for a busy computer.</summary>
    [Fact]
    public void Long_texts_do_not_block_the_server()
    {
        var words = string.Join(' ', Enumerable.Range(0, 2800).Select(i => $"word{(char)('a' + i % 26)}{(char)('a' + i / 26 % 26)}{(char)('a' + i / 676)}"));
        string[] texts = [new('a', 20_000), new('1', 20_000), words, string.Concat(Enumerable.Repeat("Instructor ", 1800)), "Instructors " + string.Concat(Enumerable.Repeat("1, ", 6600)),
            string.Concat(Enumerable.Repeat("0 ", 10_000)), string.Concat(Enumerable.Repeat("Zorvan al ", 2000))];
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (var text in texts)
        {
            names.Mentioned(text, Fixed);
            names.FindsNameOrEmail(names.HideInQuestion(text, Fixed), Fixed);
        }
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
    }

    [Fact]
    public void In_a_fact_a_word_that_is_only_by_chance_a_name_part_is_removed_and_not_given_a_code()
    {
        Assert.Equal($"{Code(14)} did not tick {InstructorNames.Removed} 2", names.HideInFact("Netta Sampelworth did not tick Mirelda 2", Fixed));
        Assert.Equal("Students 1–2 of the course", names.HideInFact("Students 1–2 of the course", Fixed));
    }

    [Theory]
    [InlineData("the load of Quillbeck", true)]
    [InlineData("the load of QUILLY", true)]
    [InlineData("the load of al demonary", true)]
    [InlineData("write to a@b", true)]
    [InlineData("the load of Instructor 07", false)]
    [InlineData("Hall S-212 at 16:00, M. and Z.", false)]
    public void The_last_check_finds_what_is_left(string text, bool found) => Assert.Equal(found, names.FindsNameOrEmail(text, Fixed));

    [Fact]
    public void The_fixed_instructions_pass_the_check_even_when_a_name_part_is_one_of_their_words()
    {
        var odd = new InstructorNames([new(1, "Plain Instructor", []), new(2, "Will Quillbeck", []), new(3, "Zorvan Z", ["S"])], []);
        Assert.False(odd.FindsNameOrEmail(new AssistantPrompt(["Hall S-212 is full."], [], "Is it?").CompleteText, Fixed));
        // In a question the word still counts as the name, to be on the safe side.
        Assert.DoesNotContain("will", odd.HideInQuestion("What will change?", Fixed), StringComparison.OrdinalIgnoreCase);
        // The complete name is found, although each word is an ordinary one.
        Assert.True(odd.FindsNameOrEmail("ask plain  instructor", Fixed));
    }

    [Fact]
    public void Codes_turn_back_into_names_in_every_form_a_model_may_write()
    {
        var number = Code(11)["Instructor ".Length..];
        var other = Code(14)["Instructor ".Length..];
        Assert.Equal("Dr. Zorvan Quillbeck: 3", names.Restore($"Instructor {number}: 3"));
        Assert.Equal("Dr. Zorvan Quillbeck's", names.Restore($"instructor\u202F{number}'s"));
        Assert.Equal("Dr. Zorvan Quillbeck", names.Restore($"INSTRUCTOR-{number}"));
        Assert.Equal("Dr. Zorvan Quillbeck", names.Restore($"Instructor {number.TrimStart('0')}"));
        Assert.Equal("Dr. Zorvan Quillbeck and Netta Sampelworth are", names.Restore($"Instructors {number} and {other} are"));
        Assert.Equal("Instructor 99 and Instructor 041", names.Restore("Instructor 99 and Instructor 041"));
    }

    /// <summary>The same person gets different codes, so answers to several questions can't be put together by code.</summary>
    [Fact]
    public void Codes_are_drawn_again_for_each_question()
    {
        var codes = Enumerable.Range(0, 60).Select(_ => new InstructorNames(People, []).HideInFact(People[0].Name, Fixed)).Distinct();
        Assert.True(codes.Count() > 1);
    }
}
