using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Tests.Import;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Genetic;
using Timetabling.Solver.Model;

namespace Timetabling.Api.Tests;

/// <summary>
/// A term without placeholders is not touched by D-65 (D-41, §19.1), so the benchmark stays valid: the same solver input, the
/// same penalties of the imported timetable and the same GA timetable for one seed. The values were recorded with this test on
/// commit b4b554a, before the change. If the import, the template, the evaluator or the GA is changed on purpose later, record
/// them again: on 16-12-2026 the Summer draft went from 267 to 280 hard violations, because its 13 classroom sections without
/// a hall are now reported (HC-028, D-69). The input and the GA timetables stayed the same.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class NoPlaceholderTests(TestDatabase database)
{
    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    private static string Set<T>(IEnumerable<T> items) => string.Join(',', items.Order());

    /// <summary>Everything the solvers read, as text in a fixed order.</summary>
    private static string Input(ProblemInstance i) => string.Join('\n',
    [
        $"{i.TermKind} {i.SlotCount} {i.OverflowSlot} {i.Locks.Count} {i.StartingVersion is null}",
        .. i.Patterns.Select(p => $"{p.Id} {p.Code} {p.Days} {p.Allowed} {p.SessionDay}"),
        .. i.Halls.Select(h => h.ToString()),
        .. i.Courses.Select(c => $"{c.Id} {c.Label} {c.SectionLimit} {c.NeedsComputers} {c.IsOnline} {c.MeetingSlots} {Set(c.FixedHallIds)} {c.IsPlaceholder} {c.IsBootcamp}"),
        .. i.Sections.Select(s => s.ToString()),
        .. i.Instructors.Select(t => $"{t.Id} {t.Rank} {t.MaxSections} {t.MaxSubjects} {t.MinSections} {Set(t.TickedCourseIds)} {Set(t.EligibleCourseIds)} "
            + $"{(t.Preference is { } p ? $"{Set(p.PreferredSlots)} {p.OkWithSaturday} {p.Priority}" : "")} {Set(t.Unavailable)}"),
        .. i.ClashGroups.Select(g => $"{g.Name} {g.YearLevel} {string.Join(',', g.CourseIds)} {Set(g.RequiredCourseIds)}"),
        .. i.Rules.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => $"{r.Key} {r.Value}"),
    ]);

    [DbTheory]
    [InlineData("Fall 2026/27", "45daf0b951ba9bd3", "12 24370 2adcb9003d498623", "2006710 4029f7a810f31b2b")]
    [InlineData("Summer 2025/26", "fb6c60d147a298a0", "280 67440 d19644f9459474b1", "132052600 9639c8f85e676989")]
    public async Task D_41_the_input_the_penalties_and_the_GA_timetable_are_the_recorded_ones(string termName, string input, string penalties, string ga)
    {
        await database.ResetAsync();   // fixed identifiers
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!;
        await new SourceDataImporter(database.CreateContext).ImportAsync(dir);
        await using var db = database.CreateContext();
        var term = await db.Terms.SingleAsync(t => t.Name == termName);
        var builder = new ProblemInstanceBuilder(db);
        var instance = await builder.BuildAsync(term.Id);
        var draft = await builder.LoadVersionAsync(await db.TimetableVersions.Where(v => v.TermId == term.Id).Select(v => v.Id).SingleAsync());
        var result = Evaluator.Default().Evaluate(instance, draft);
        var rules = string.Join('|', result.SoftScores.Select(s => $"{s.RuleId}:{s.Units}:{s.Penalty}"));
        var scores = $"{result.HardViolations.Count} {result.SoftPenalty} {Hash(rules)}";
        var run = await new GeneticScheduler().SolveAsync(instance, new SolveOptions(60, 4, 1) { MaxGenerations = 10 }, null, CancellationToken.None);
        var timetable = $"{run.Objective} {Hash(string.Join('|', run.Timetable!.Placements))}";
        Assert.Equal((input, penalties, ga), (Hash(Input(instance)), scores, timetable));
    }
}
