using Microsoft.EntityFrameworkCore;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Infrastructure.Import;

/// <summary>
/// The clash groups that come from the study plans (FR-016, D-15, D-44, HC-024, HC-030): one per plan × program × year
/// level, electives in their year. Used by the import and by the settings screen, so both give the same groups. Manual
/// groups are never touched.
/// </summary>
public sealed class GeneratedClashGroups(TimetablingDbContext db)
{
    /// <summary>
    /// Makes the generated groups match the stored plan courses, saves them, and returns their number. Placeholders in a
    /// group stay: they are the administrator's data, not from the plans (FR-056, D-52).
    /// </summary>
    public async Task<int> RebuildAsync(CancellationToken ct = default)
    {
        var rows = await db.PlanCourses.AsNoTracking().ToListAsync(ct);
        var courses = await db.CourseGroups.ToDictionaryAsync(g => g.Id, ct);
        var generated = await db.ClashGroups.Include(c => c.Courses).Where(c => !c.IsManual).ToDictionaryAsync(c => c.Name, ct);

        var names = new HashSet<string>();
        foreach (var plan in rows.GroupBy(p => (p.Plan, p.Program, p.YearLevel)))
        {
            var name = ReferenceImporter.ClashGroupName(plan.Key.Plan, plan.Key.Program, plan.Key.YearLevel);
            names.Add(name);
            if (!generated.TryGetValue(name, out var group))
            {
                group = new ClashGroup { Name = name, Plan = plan.Key.Plan, Program = plan.Key.Program, YearLevel = plan.Key.YearLevel };
                db.ClashGroups.Add(group);
            }
            var wanted = plan.Select(p => courses[p.CourseGroupId]).Distinct().ToList();
            group.Courses.RemoveAll(c => !c.IsPlaceholder && !wanted.Contains(c));
            group.Courses.AddRange(wanted.Except(group.Courses).ToList());
        }

        // Groups without a plan course: removed, or left with only their placeholders.
        foreach (var group in generated.Values.Where(c => !names.Contains(c.Name)))
        {
            group.Courses.RemoveAll(c => !c.IsPlaceholder);
            if (group.Courses.Count == 0) db.ClashGroups.Remove(group);
        }
        await db.SaveChangesAsync(ct);
        return names.Count;
    }
}
