using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Import;

namespace Timetabling.Api.Tests.Import;

/// <summary>
/// D-52: re-import never overwrites screen edits. Codes, fixed halls and admin-allowed courses: only missing items are
/// added; edited values are kept; every difference is listed in the import report. The planned term's offering is not
/// imported again once it exists.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class ReimportKeepsEditsTests(TestDatabase database)
{
    [DbFact]
    public async Task Reimport_adds_only_what_is_missing_and_reports_differences()
    {
        await database.ResetAsync();
        try
        {
            var dir = Path.GetDirectoryName(Path.GetDirectoryName(SourceData.Workbook(SourceData.Fall2026)))!;
            var importer = new SourceDataImporter(database.CreateContext);
            await importer.ImportAsync(dir);

            // Edits as the management screens would make them.
            int sectionId, extraAllowedGroup, allowedPerson, sysAdmin;
            await using (var db = database.CreateContext())
            {
                var foc = await db.CourseGroups.Include(g => g.Codes).Include(g => g.FixedHalls).SingleAsync(g => g.Label == "FoC");
                foc.Codes.RemoveAll(c => c.Code == "40303130");          // removed on the screen
                foc.Codes.Add(new CourseCode { Code = "X999" });          // added on the screen
                foc.FixedHalls.RemoveAll(h => h.Code == "IJC-02");
                foc.FixedHalls.Add(await db.Halls.SingleAsync(h => h.Code == "S-208"));
                (await db.CourseGroups.SingleAsync(g => g.Label == "AI")).NeedsComputers = false;
                (await db.CourseGroups.SingleAsync(g => g.Label == "DB")).Title = "Database Design (edited)";

                var term = await db.Terms.SingleAsync(t => t.Name == "Fall 2026/27");
                allowedPerson = (await db.Instructors.SingleAsync(i => i.Name == PrivateNames.Allowed)).Id;
                sysAdmin = (await db.CourseGroups.SingleAsync(g => g.Label == "Sys Admin")).Id;
                await db.Eligibilities.Where(e => e.InstructorId == allowedPerson && e.CourseGroupId == sysAdmin
                                                  && e.Source == EligibilitySource.AllowedByAdmin).ExecuteDeleteAsync();
                extraAllowedGroup = (await db.CourseGroups.SingleAsync(g => g.Label == "Cloud")).Id;
                db.Eligibilities.Add(new Eligibility
                {
                    InstructorId = allowedPerson, CourseGroupId = extraAllowedGroup, Source = EligibilitySource.AllowedByAdmin, TermId = term.Id,
                });

                var section = await db.Sections.FirstAsync(s => db.Offerings.Any(o => o.Id == s.OfferingId && o.TermId == term.Id));
                section.PlanningSize = 20;
                section.IsActive = false;                                 // deactivated on the screen (D-83)
                sectionId = section.Id;
                await db.SaveChangesAsync();
            }

            var report = await importer.ImportAsync(dir);

            await using var check = database.CreateContext();
            var foc2 = await check.CourseGroups.Include(g => g.Codes).Include(g => g.FixedHalls).SingleAsync(g => g.Label == "FoC");
            Assert.Contains(foc2.Codes, c => c.Code == "X999");                     // screen edit kept
            Assert.Contains(foc2.Codes, c => c.Code == "40303130");                 // missing code added
            Assert.Contains(foc2.FixedHalls, h => h.Code == "S-208");               // kept
            Assert.Contains(foc2.FixedHalls, h => h.Code == "IJC-02");              // missing hall added
            Assert.False((await check.CourseGroups.SingleAsync(g => g.Label == "AI")).NeedsComputers);
            Assert.Equal("Database Design (edited)", (await check.CourseGroups.SingleAsync(g => g.Label == "DB")).Title);
            Assert.True(await check.Eligibilities.AnyAsync(e => e.InstructorId == allowedPerson && e.CourseGroupId == extraAllowedGroup
                                                                && e.Source == EligibilitySource.AllowedByAdmin));   // kept
            Assert.True(await check.Eligibilities.AnyAsync(e => e.InstructorId == allowedPerson && e.CourseGroupId == sysAdmin
                                                                && e.Source == EligibilitySource.AllowedByAdmin));   // missing → added
            Assert.Equal(20, (await check.Sections.SingleAsync(s => s.Id == sectionId)).PlanningSize);               // offering not re-imported
            Assert.False((await check.Sections.SingleAsync(s => s.Id == sectionId)).IsActive);

            var differences = report.Issues.Where(i => i.Kind == ReferenceImporter.DifferenceKind).Select(i => i.Item).ToList();
            Assert.Contains(differences, d => d.StartsWith("FoC: code X999"));
            Assert.Contains(differences, d => d.StartsWith("FoC: fixed hall S-208"));
            Assert.Contains(differences, d => d.StartsWith("AI: needs computers"));
            Assert.Contains(differences, d => d.StartsWith("DB: title"));
            Assert.Contains(differences, d => d.StartsWith($"{PrivateNames.Allowed}: allowed 'Cloud'"));
            Assert.Contains(report.Issues, i => i.Kind == "Planned term kept");
            Assert.Equal(1, report.Counts["Allowed by administrator added"]);
        }
        finally
        {
            await database.ResetAsync();   // leave no edited data for the other tests of the collection
        }
    }
}
