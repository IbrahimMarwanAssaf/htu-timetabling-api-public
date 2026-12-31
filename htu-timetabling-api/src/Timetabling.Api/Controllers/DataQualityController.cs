using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Auth;
using Timetabling.Api.Controllers.Management;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import.Upload;
using Timetabling.Infrastructure.Quality;

namespace Timetabling.Api.Controllers;

/// <summary>The data-quality check of a term before a run (FR-023, RPT-012, D-83; contract part C). It warns and never blocks.</summary>
[Authorize(Policy = Policies.AdminOrDean)]
[ApiController]
[Route("api/terms/{termId:int}/data-quality")]
public class DataQualityController(TimetablingDbContext db) : ControllerBase
{
    public sealed record DataQualityItemDto(string Code, IssueSeverity Severity, string Message, string? RuleId, QualityEntity Entity, int? EntityId, string? EntityName);

    /// <summary>The numbers of errors and warnings, and all items: errors first, then warnings, then information.</summary>
    public sealed record DataQualityDto(int TermId, DateTimeOffset CheckedAt, int Errors, int Warnings, List<DataQualityItemDto> Items);

    /// <summary>Checks the stored data of the term now. Locks are checked only in versions the reader may see (D-51).</summary>
    [HttpGet]
    [ProducesResponseType<DataQualityDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
    public async Task<ActionResult<DataQualityDto>> Get(int termId, CancellationToken ct)
    {
        if (await db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Id == termId, ct) is not { } term) return NotFound();
        var versions = await db.TimetableVersions.AsNoTracking().VisibleTo(User).Where(v => v.TermId == termId).OrderBy(v => v.CreatedAt)
            .Select(v => new CheckedVersion(v.Id, v.Name, v.Origin)).ToListAsync(ct);
        var items = await new DataQualityCheck(db).CheckAsync(term, versions, ct);
        return new DataQualityDto(termId, DateTimeOffset.UtcNow, items.Count(i => i.Severity == IssueSeverity.Error), items.Count(i => i.Severity == IssueSeverity.Warning),
            items.Select(i => new DataQualityItemDto(i.Code, i.Severity, i.Message, i.RuleId, i.Entity, i.EntityId, i.EntityName)).ToList());
    }
}
