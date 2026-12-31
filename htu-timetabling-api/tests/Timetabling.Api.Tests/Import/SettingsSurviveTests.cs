using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Import;
using Timetabling.Infrastructure.Import.Reference;

namespace Timetabling.Api.Tests.Import;

/// <summary>D-52, D-83: what the administrator changed in the settings survives a migration and a re-import.</summary>
[Collection(DatabaseCollection.Name)]
public class SettingsSurviveTests(TestDatabase database)
{
    [DbFact]
    public async Task Edited_seed_rows_survive_the_next_migrations()
    {
        try
        {
            await using (var db = database.CreateContext())
            {
                await db.Database.EnsureDeletedAsync();
                await db.GetService<IMigrator>().MigrateAsync("20261220120833_RunFirstFeasible");   // the last one before the settings
                await db.Database.ExecuteSqlRawAsync("""
                    UPDATE rank_limits SET max_sections = 9 WHERE rank = 5;
                    UPDATE time_slots SET start = '08:00', "end" = '09:30' WHERE index = 1;
                    UPDATE day_patterns SET code = 'EDITED' WHERE id = 5;
                    DELETE FROM day_patterns WHERE id = 6;
                    INSERT INTO clash_groups (name, program, plan, year_level) VALUES ('2022-CS-Y4', 1, 2022, 4), ('Evening students', 1, 2022, 4);
                    """);
            }
            await using (var db = database.CreateContext()) await db.Database.MigrateAsync();

            await using var check = database.CreateContext();
            Assert.Equal(9, (await check.RankLimits.SingleAsync(r => r.Rank == Rank.Lecturer)).MaxSections);
            Assert.Equal(new TimeOnly(8, 0), (await check.TimeSlots.SingleAsync(s => s.Index == 1)).Start);
            Assert.Equal("EDITED", (await check.DayPatterns.SingleAsync(p => p.Id == 5)).Code);
            Assert.False(await check.DayPatterns.AnyAsync(p => p.Id == 6));
            var limits = await check.SectionLimits.SingleAsync();
            Assert.Equal((22, 24), (limits.Pearson, limits.Other));                                                // D-20
            Assert.Equal(3, await check.Programs.CountAsync());
            // A group with a name of its own was never generated, so it stays the administrator's.
            Assert.Equal(["Evening students"], await check.ClashGroups.Where(c => c.IsManual).Select(c => c.Name).ToListAsync());
        }
        finally
        {
            await database.ResetAsync();
        }
    }

    [DbFact]
    public async Task Reimport_keeps_edited_plans_limits_and_manual_groups()
    {
        await database.ResetAsync();
        try
        {
            var reference = ImportReference.Load();
            await using (var db = database.CreateContext()) await new ReferenceImporter(db).ImportAsync(reference);
            int count, manual, removedCourse, moved;
            await using (var db = database.CreateContext())
            {
                count = await db.PlanCourses.CountAsync();
                var y4 = await db.PlanCourses.Where(p => p.Plan == PlanVersion.Plan2022 && p.Program == StudyProgram.CS && p.YearLevel == 4).OrderBy(p => p.Id).ToListAsync();
                var (gone, elsewhere, changed) = (y4[0], y4[1], y4[2]);
                (removedCourse, moved) = (gone.CourseGroupId, elsewhere.CourseGroupId);
                // As the settings endpoints do it.
                await RemovalRecords.RemovedAsync(db, RemovedItemKind.PlanCourse, gone.CourseGroupId, code: RemovalRecords.PlanKey(gone.Plan, gone.Program, gone.Semester), by: "test");
                db.PlanCourses.Remove(gone);
                await RemovalRecords.RemovedAsync(db, RemovedItemKind.PlanCourse, elsewhere.CourseGroupId, code: RemovalRecords.PlanKey(elsewhere.Plan, elsewhere.Program, elsewhere.Semester), by: "test");
                (elsewhere.YearLevel, elsewhere.Semester) = (3, "Summer");
                changed.IsElective = !changed.IsElective;
                await db.SectionLimits.ExecuteUpdateAsync(u => u.SetProperty(s => s.Other, 26));
                await db.CourseGroups.Where(g => g.Pearson == PearsonLevel.None).ExecuteUpdateAsync(u => u.SetProperty(g => g.SectionLimit, 26));
                var group = new ClashGroup { Name = "Extra", IsManual = true, Program = StudyProgram.CS, Plan = PlanVersion.Plan2022, YearLevel = 4, Courses = await db.CourseGroups.Take(2).ToListAsync() };
                db.Add(group);
                await db.SaveChangesAsync();
                await new GeneratedClashGroups(db).RebuildAsync();
                manual = group.Id;
                // One course is missing, as after a new import file: it is added with the stored limit.
                var fresh = await db.CourseGroups.SingleAsync(g => g.Label == "FoC");
                await db.PlanCourses.Where(p => p.CourseGroupId == fresh.Id).ExecuteDeleteAsync();
                await db.CourseGroups.Where(g => g.Id == fresh.Id).ExecuteDeleteAsync();
            }

            ImportReport report;
            await using (var db = database.CreateContext()) report = await new ReferenceImporter(db).ImportAsync(reference);

            await using var check = database.CreateContext();
            Assert.Equal(count - 1, await check.PlanCourses.CountAsync());   // FoC is back, the removed course is not
            Assert.False(await check.PlanCourses.AnyAsync(p => p.CourseGroupId == removedCourse && p.Program == StudyProgram.CS && p.Plan == PlanVersion.Plan2022));
            Assert.Equal("Summer", (await check.PlanCourses.SingleAsync(p => p.CourseGroupId == moved && p.Program == StudyProgram.CS && p.Plan == PlanVersion.Plan2022)).Semester);
            Assert.Equal(26, (await check.CourseGroups.SingleAsync(g => g.Label == "FoC")).SectionLimit);
            Assert.Equal(2, (await check.ClashGroups.Include(c => c.Courses).SingleAsync(c => c.Id == manual)).Courses.Count);
            var cs = await check.ClashGroups.Include(c => c.Courses).Where(c => c.Plan == PlanVersion.Plan2022 && c.Program == StudyProgram.CS && !c.IsManual).ToDictionaryAsync(c => c.YearLevel);
            Assert.DoesNotContain(cs[4].Courses, c => c.Id == removedCourse || c.Id == moved);
            Assert.Contains(cs[3].Courses, c => c.Id == moved);

            Assert.Equal(2, report.Issues.Count(i => i.Kind == RemovalRecords.SkippedKind && i.Item.Contains("2022-CS Y4")));
            var differences = report.Issues.Where(i => i.Kind == ReferenceImporter.DifferenceKind).Select(i => i.Item).ToList();
            Assert.Single(differences, d => d.Contains("2022-CS Summer is not in the reference file"));
            Assert.Single(differences, d => d.Contains("2022-CS Y4") && d.Contains("the reference file says"));
        }
        finally
        {
            await database.ResetAsync();
        }
    }
}
