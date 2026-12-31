using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Tests.Import;
using Timetabling.Domain;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Genetic;

namespace Timetabling.Api.Tests;

/// <summary>The synthetic smaller data sets of the size test (NFR-003, RPT-010) on the real Fall 2026/27 term.</summary>
[Collection(DatabaseCollection.Name)]
public class SizeSampleTests(TestDatabase database)
{
    [DbFact]
    public async Task A_sample_is_a_consistent_smaller_term_with_the_same_load_per_instructor()
    {
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!;
        await new SourceDataImporter(database.CreateContext).ImportAsync(dir);
        await using var db = database.CreateContext();
        var term = await db.Terms.SingleAsync(t => t.Name == "Fall 2026/27");
        var versionId = await db.TimetableVersions.Where(v => v.TermId == term.Id && v.Origin == VersionOrigin.Import).Select(v => v.Id).SingleAsync();
        var builder = new ProblemInstanceBuilder(db);
        var full = await builder.BuildAsync(term.Id);
        var draft = await builder.LoadVersionAsync(versionId);

        foreach (var (percent, count) in new[] { (25, 37), (50, 75) })
        {
            var (small, start) = SizeSample.Take(full, draft, percent);
            Assert.Equal(count, small.Sections.Count);
            Assert.Equal(small.Sections.Select(s => s.Id).Order(), start.Placements.Select(p => p.SectionId).Order());
            Assert.Equal(small.Sections.Select(s => s.CourseId).Distinct().Order(), small.Courses.Select(c => c.Id).Order());
            Assert.All(small.ClashGroups, g => Assert.Subset(small.Courses.Select(c => c.Id).ToHashSet(), g.CourseIds.ToHashSet()));
            Assert.All(start.Placements, p => Assert.True(p.InstructorId is not { } i || small.Instructors.Any(x => x.Id == i)));
            Assert.Equal(full.Halls, small.Halls);
            // Sections per instructor stay close to the real term, so the problem doesn't just become easier to staff.
            var load = (double)small.Sections.Count / small.Instructors.Count;
            Assert.InRange(load, 0.75 * full.Sections.Count / full.Instructors.Count, 1.25 * full.Sections.Count / full.Instructors.Count);

            // No randomness, and the GA solves it under the shared evaluator.
            Assert.Equal(RunInputs.DataFingerprint(small, start), RunInputs.DataFingerprint(SizeSample.Take(full, draft, percent).Instance, start));
            var result = await new GeneticScheduler().SolveAsync(small, new SolveOptions(10, 4) { Hint = start, MaxGenerations = 60 }, null, CancellationToken.None);
            Assert.Equal(count, result.Timetable!.Placements.Count);
            Assert.Empty(Evaluator.Default().Evaluate(small, result.Timetable).HardViolations);
        }
    }
}
