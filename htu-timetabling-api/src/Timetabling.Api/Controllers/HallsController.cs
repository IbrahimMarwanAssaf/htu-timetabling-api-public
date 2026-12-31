using Microsoft.AspNetCore.Authorization;
using Timetabling.Api.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Api.Controllers;

/// <summary>Halls (spec §13.0, D-18; FR-012). Open to every role for the published timetable (D-51).</summary>
[Authorize(Policy = Policies.AllRoles)]
[ApiController]
[Route("api/halls")]
public class HallsController(TimetablingDbContext db) : ControllerBase
{
    public sealed record HallDto(int Id, string Code, int Capacity, bool HasComputers, string? Equipment, bool IsActive, string[] Aliases, string? Building);

    [HttpGet]
    public async Task<ActionResult<List<HallDto>>> GetAll(CancellationToken ct) =>
        await db.Halls.AsNoTracking().OrderBy(h => h.Code)
            .Select(h => new HallDto(h.Id, h.Code, h.Capacity, h.HasComputers, h.Equipment, h.IsActive,
                h.Aliases.OrderBy(a => a.Alias).Select(a => a.Alias).ToArray(), h.Building))
            .ToListAsync(ct);
}
