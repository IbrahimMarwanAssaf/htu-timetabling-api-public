using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Api.Controllers.Management;

/// <summary>One stored version in the <c>affectedVersions</c> list of a 409 (D-83).</summary>
public sealed record AffectedVersionDto(Guid Id, string Name, VersionStatus Status);

/// <summary>
/// Which stored timetable versions a changed setting would show or score differently (D-83). Evaluation is computed
/// live, so a new limit, plan or clash group also counts for old versions. The lists are on the safe side: a listed
/// version uses the changed data, but its figures may turn out the same.
/// </summary>
internal static class AffectedVersions
{
    /// <summary>Starts a settings change: one at a time, so the settings that were checked are the ones that are changed.</summary>
    public static async Task<IDbContextTransaction> BeginSettingsChangeAsync(this TimetablingDbContext db, CancellationToken ct)
    {
        const long settingsLock = 8315;   // any number, used only here
        var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({settingsLock})", ct);
        return tx;
    }

    /// <summary>409 with the affected versions, until the change is sent again with <c>confirm: true</c>. Null = go on.</summary>
    public static async Task<ObjectResult?> NeedsConfirmationAsync(this ControllerBase c, IQueryable<TimetableVersion> affected, bool confirm, CancellationToken ct)
    {
        if (confirm) return null;
        var versions = await affected.AsNoTracking().OrderBy(v => v.TermId).ThenBy(v => v.CreatedAt)
            .Select(v => new AffectedVersionDto(v.Id, v.Name, v.Status)).ToListAsync(ct);
        if (versions.Count == 0) return null;
        var problem = c.ProblemDetailsFactory.CreateProblemDetails(c.HttpContext, StatusCodes.Status409Conflict,
            title: "The change affects stored timetable versions.",
            detail: $"{versions.Count} stored {(versions.Count == 1 ? "version uses" : "versions use")} these settings and may be shown or scored "
                    + "differently afterwards. Send the change again with confirm to go on (D-83).");
        problem.Extensions["affectedVersions"] = versions;
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status409Conflict, ContentTypes = { ManagementResults.ProblemJson } };
    }

    /// <summary>
    /// Versions that a clash-group change touches: those with a section of <paramref name="courseIds"/> in a term where the
    /// group applies. Which plan a year level follows depends on the term (D-12, D-44).
    /// </summary>
    public static async Task<IQueryable<TimetableVersion>> WithClashGroupAsync(this TimetablingDbContext db,
        IEnumerable<(PlanVersion Plan, int YearLevel)> groups, IEnumerable<int> courseIds, CancellationToken ct)
    {
        var (keys, courses) = (groups.ToList(), courseIds.Distinct().ToList());
        var terms = (await db.Terms.AsNoTracking().ToListAsync(ct))
            .Where(t => keys.Any(g => ClashGroupSelection.PlanFor(g.YearLevel, t.AcademicYearStart) == g.Plan)).Select(t => t.Id).ToList();
        return db.TimetableVersions.Where(v => terms.Contains(v.TermId)
            && v.Assignments.Any(a => db.Offerings.Any(o => o.Id == a.Section!.OfferingId && courses.Contains(o.CourseGroupId))));
    }
}
