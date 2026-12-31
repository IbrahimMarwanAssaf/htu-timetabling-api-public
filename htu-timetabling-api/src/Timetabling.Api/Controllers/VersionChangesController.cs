using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Auth;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver.Evaluation;

namespace Timetabling.Api.Controllers;

/// <summary>Changes of a re-optimised version against the version its run started from (SC-013, D-59, FR-034).</summary>
[Authorize(Policy = Policies.AdminOrDean)]
[ApiController]
[Route("api/versions/{id:guid}/changes")]
public class VersionChangesController(TimetablingDbContext db) : ControllerBase
{
    /// <summary>
    /// <c>Total</c> = <c>Time</c> + <c>Hall</c> + <c>Instructor</c>. <c>ChangeWeight</c> is the cost per change the run
    /// used; null for a run made before D-59, which did not count changes. <c>BaseVersionName</c> is null when the
    /// role may not see the starting version, e.g. the Dean and a Draft (D-51); the counts are still shown.
    /// </summary>
    public sealed record VersionChangesDto(
        Guid VersionId, Guid BaseVersionId, string? BaseVersionName, Guid RunId, int? ChangeWeight, int Total, int Time, int Hall, int Instructor);

    /// <summary>
    /// Number of changed times, halls and instructors (D-59): day pair and slot together are one change, and filling
    /// something that was empty is none, nor is the hall of an online section, which is ignored (D-68). Compares both versions as they are now. 404 when the version was not made
    /// with 'Re-optimise from this version', or its starting version no longer exists.
    /// </summary>
    [HttpGet]
    [ProducesResponseType<VersionChangesDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<ActionResult<VersionChangesDto>> Get(Guid id, CancellationToken ct)
    {
        var version = await db.TimetableVersions.AsNoTracking().VisibleTo(User).Where(v => v.Id == id)
            .Select(v => new { v.RunId, BaseId = v.Run == null ? null : v.Run.BaseVersionId, Weight = v.Run == null ? null : v.Run.ChangeWeight })
            .SingleOrDefaultAsync(ct);
        if (version is null) return NotFound();
        if (version is not { RunId: { } runId, BaseId: { } baseId })
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "No starting version to compare with.",
                detail: "This version was not made with 'Re-optimise from this version', or its starting version has been deleted.");

        var name = await db.TimetableVersions.VisibleTo(User).Where(v => v.Id == baseId).Select(v => v.Name).SingleOrDefaultAsync(ct);
        var builder = new ProblemInstanceBuilder(db);
        var online = (await db.Assignments.Where(a => a.VersionId == id)
            .Join(db.Sections, a => a.SectionId, s => s.Id, (_, s) => s)
            .Join(db.Offerings, s => s.OfferingId, o => o.Id, (s, o) => new { s.Id, IsOnline = o.CourseGroup!.IsOnline && !o.CourseGroup.IsPlaceholder })
            .Where(x => x.IsOnline).Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        var c = ChangeCounts.Between(await builder.LoadVersionAsync(baseId, ct), await builder.LoadVersionAsync(id, ct), online);
        return new VersionChangesDto(id, baseId, name, runId, version.Weight, c.Total, c.Time, c.Hall, c.Instructor);
    }
}
