using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Import.Reference;

namespace Timetabling.Api.Tests.Import;

/// <summary>The embedded reference file loads and matches the benchmark (D-13, D-37, D-39). No database needed.</summary>
public class ImportReferenceTests
{
    private static readonly ImportReference R = ImportReference.Load();

    [Fact]
    public void Loads_embedded_file()
    {
        Assert.Equal(52, R.CourseGroups.Count);
        Assert.Equal(140, R.PlanCourses.Count);
        Assert.Equal("FoC", R.CanonicalLabel("Foc"));
        Assert.Equal("Big Data", R.CanonicalLabel("Big Data and Vis."));
        Assert.Equal(PrivateNames.Aliased, R.InstructorNameAliases[PrivateNames.AliasSpelling]);
    }

    [Fact]
    public void Every_plan_course_label_is_a_course_group()
    {
        var labels = R.CourseGroups.Select(g => g.Label).ToHashSet();
        Assert.All(R.PlanCourses, p => Assert.Contains(R.CanonicalLabel(p.Label), labels));
        Assert.All(R.PlanCourses, p => Assert.InRange(p.YearLevel, 1, 4));
    }
}

/// <summary>ReferenceImporter against PostgreSQL (FR-020, FR-016, D-12, D-15, D-20).</summary>
[Collection(DatabaseCollection.Name)]
public class ReferenceImporterTests(TestDatabase database)
{
    [DbFact]
    public async Task Imports_reference_data_and_is_repeatable()
    {
        var reference = ImportReference.Load();
        ImportReport first, second;
        await using (var db = database.CreateContext()) first = await new ReferenceImporter(db).ImportAsync(reference);
        await using (var db = database.CreateContext()) second = await new ReferenceImporter(db).ImportAsync(reference);

        Assert.Empty(first.Issues);
        // Other database tests may have imported first, so the first run either adds or updates all 52.
        Assert.Equal(52, first.Counts.GetValueOrDefault("Course groups added") + first.Counts.GetValueOrDefault("Course groups existing"));
        Assert.Equal(52, second.Counts["Course groups existing"]);
        Assert.False(second.Counts.ContainsKey("Course groups added"));

        await using var check = database.CreateContext();
        Assert.Equal(52, await check.CourseGroups.CountAsync());
        Assert.Equal(second.Counts["Plan courses"], await check.PlanCourses.CountAsync());
        Assert.Equal(24, await check.ClashGroups.CountAsync());   // 2 plans × 3 programs × 4 year levels

        var foc = await check.CourseGroups.Include(g => g.FixedHalls).Include(g => g.Codes).SingleAsync(g => g.Label == "FoC");
        Assert.Equal(["IJC-01", "IJC-02"], foc.FixedHalls.Select(h => h.Code).Order());   // HC-021
        Assert.Equal(["303131", "40303130"], foc.Codes.Select(c => c.Code).Order());
        Assert.Equal(24, foc.SectionLimit);                                                // D-20

        var programming = await check.CourseGroups.SingleAsync(g => g.Label == "Programming");
        Assert.Equal(22, programming.SectionLimit);                                        // Pearson HNC (D-20)
        Assert.True((await check.CourseGroups.SingleAsync(g => g.Label == "CRP")).IsOnline);               // D-07
        Assert.Equal(2, (await check.CourseGroups.SingleAsync(g => g.Label == "Game Design")).MeetingSlots); // D-39

        // HC-030: 2022 CS electives sit in the Y4 clash group with the required Y4 courses.
        var cs4 = await check.ClashGroups.Include(c => c.Courses).SingleAsync(c => c.Name == "2022-CS-Y4");
        Assert.Contains(cs4.Courses, g => g.Label == ".Net");
        Assert.Equal(PlanVersion.Plan2022, cs4.Plan);

        // '201471' serves two Special Topics groups (D-14).
        Assert.Equal(2, await check.CourseCodes.CountAsync(c => c.Code == "201471"));
    }
}
