using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Tests.Import;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Solving;

namespace Timetabling.Api.Tests;

/// <summary>SC-022 minimum load in the snapshot (D-22, D-52): the per-person override counts in Fall/Spring only.</summary>
[Collection(DatabaseCollection.Name)]
public class ProblemInstanceBuilderTests(TestDatabase database)
{
    [DbFact]
    public async Task Minimum_load_override_applies_to_Fall_and_Spring_only()
    {
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!;
        await new SourceDataImporter(database.CreateContext).ImportAsync(dir);

        await using var db = database.CreateContext();
        var instructor = await db.Instructors.FirstAsync(i => i.AvailableInSummer && i.IsActive);
        var original = instructor.MinSectionsOverride;
        instructor.MinSectionsOverride = 0;
        await db.SaveChangesAsync();
        try
        {
            var fall = await db.Terms.SingleAsync(t => t.Name == "Fall 2026/27");
            var summer = await db.Terms.SingleAsync(t => t.Name == "Summer 2025/26");
            var builder = new ProblemInstanceBuilder(db);
            Assert.Equal(0, (await builder.BuildAsync(fall.Id)).Instructors.Single(i => i.Id == instructor.Id).MinSections);
            Assert.Equal(1, (await builder.BuildAsync(summer.Id)).Instructors.Single(i => i.Id == instructor.Id).MinSections);
        }
        finally
        {
            instructor.MinSectionsOverride = original;
            await db.SaveChangesAsync();
        }
    }
}
