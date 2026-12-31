using Microsoft.AspNetCore.Authorization;
using Timetabling.Api.Auth;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Api.Controllers.Management;

/// <summary>
/// Hall editing (FE-06; FR-012, FR-014, spec §13.0, D-18, D-19, D-83): adding a hall, and its capacity, computers, equipment,
/// building, active flag and aliases. The hall code never changes (D-18). The list is <c>GET /api/halls</c>.
/// </summary>
[Authorize(Policy = Policies.AdminOrDean)]
[ApiController]
[Route("api/halls")]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ManagementResults.ProblemJson)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, ManagementResults.ProblemJson)]
public class HallManagementController(TimetablingDbContext db) : ControllerBase
{
    /// <summary>
    /// <c>Capacity</c>: maximum students (HC-004); with computers, the number of PCs equals the capacity (D-18).
    /// <c>Equipment</c>: special equipment such as "IoT" (HC-022); empty = none. Inactive halls are left out of runs.
    /// </summary>
    public sealed record HallUpdateRequest(
        [Required, Range(1, int.MaxValue)] int? Capacity,
        [Required] bool? HasComputers,
        [StringLength(100)] string? Equipment,
        [Required] bool? IsActive,
        [StringLength(100)] string? Building = null);

    /// <summary>A new hall; it is active at once. The other fields are as in <see cref="HallUpdateRequest"/>.</summary>
    public sealed record HallCreateRequest(
        [Required, StringLength(100)] string Code,
        [Required, Range(1, int.MaxValue)] int? Capacity,
        [Required] bool? HasComputers,
        [StringLength(100)] string? Equipment = null,
        [StringLength(100)] string? Building = null);

    public sealed record HallAliasRequest([Required, StringLength(100)] string Alias);

    public sealed record HallDetailDto(int Id, string Code, int Capacity, bool HasComputers, string? Equipment, bool IsActive, string[] Aliases, string? Building);

    [ProducesResponseType(StatusCodes.Status200OK)]
    [HttpGet("{id:int}")]
    public async Task<ActionResult<HallDetailDto>> Get(int id, CancellationToken ct) =>
        await LoadAsync(id, ct) is { } dto ? dto : NotFound();

    /// <summary>
    /// Adds a hall (FR-014, D-83). It can be used at once in new runs and manual moves. 409 when the code is already a hall code or
    /// an alias, whatever its upper and lower case: the workbook import finds halls by both (D-18).
    /// </summary>
    [ProducesResponseType<HallDetailDto>(StatusCodes.Status201Created)]
    [Authorize(Policy = Policies.Admin)]
    [HttpPost]
    public async Task<ActionResult<HallDetailDto>> Add(HallCreateRequest request, CancellationToken ct)
    {
        await using var tx = await LockNamesAsync(ct);
        var code = request.Code.Trim();
        if (await NameUsedAsync(code, ct) is { } used) return used;
        var hall = new Hall
        {
            Code = code, Capacity = request.Capacity!.Value, HasComputers = request.HasComputers!.Value,   // HC-004, HC-023, D-18, D-19
            Equipment = ManagementResults.Clean(request.Equipment), Building = ManagementResults.Clean(request.Building),
        };
        db.Halls.Add(hall);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = hall.Id }, await LoadAsync(hall.Id, ct));
    }

    /// <summary>One new code or alias at a time: they are in two tables, so no index can keep them apart. Reading halls goes on.</summary>
    private async Task<IDbContextTransaction> LockNamesAsync(CancellationToken ct)
    {
        var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE halls, hall_aliases IN SHARE ROW EXCLUSIVE MODE", ct);
        return tx;
    }

    /// <summary>409 when the name is an alias or a hall code already, or null.</summary>
    private async Task<ObjectResult?> NameUsedAsync(string name, CancellationToken ct)
    {
        var lower = name.ToLower();
        if (await db.HallAliases.AnyAsync(a => a.Alias.ToLower() == lower, ct)) return this.ConflictProblem($"The alias '{name}' is already used.");
        if (await db.Halls.AnyAsync(h => h.Code.ToLower() == lower, ct)) return this.ConflictProblem($"'{name}' is a hall code.");
        return null;
    }

    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.Admin)]
    [HttpPut("{id:int}")]
    public async Task<ActionResult<HallDetailDto>> Update(int id, HallUpdateRequest request, CancellationToken ct)
    {
        var hall = await db.Halls.FindAsync([id], ct);
        if (hall is null) return NotFound();

        // HC-023, D-19: a hall fixed for a course that needs computers must keep its computers.
        if (request.HasComputers == false)
        {
            var bound = await db.CourseGroups.Where(g => g.NeedsComputers && g.FixedHalls.Any(h => h.Id == id))
                .Select(g => g.Label).OrderBy(l => l).ToListAsync(ct);
            if (bound.Count > 0)
                return this.RuleViolation("HC-023", nameof(request.HasComputers),
                    $"{hall.Code} is a fixed hall of {string.Join(", ", bound)}, which need computers (D-19). Change those course groups first.");
        }

        hall.Capacity = request.Capacity!.Value;                  // HC-004, D-18
        hall.HasComputers = request.HasComputers!.Value;          // D-18, D-19
        hall.Equipment = ManagementResults.Clean(request.Equipment);   // HC-022
        hall.Building = ManagementResults.Clean(request.Building);     // FR-014, D-83
        hall.IsActive = request.IsActive!.Value;
        await db.SaveChangesAsync(ct);
        return await LoadAsync(id, ct) is { } dto ? dto : NotFound();
    }

    /// <summary>Adds a name variant used in the workbooks, e.g. "W-B07" for W07 (D-18). Unique across halls and codes.</summary>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.Admin)]
    [HttpPost("{id:int}/aliases")]
    public async Task<ActionResult<HallDetailDto>> AddAlias(int id, HallAliasRequest request, CancellationToken ct)
    {
        if (!await db.Halls.AnyAsync(h => h.Id == id, ct)) return NotFound();
        var alias = request.Alias.Trim();
        await using var tx = await LockNamesAsync(ct);
        if (await NameUsedAsync(alias, ct) is { } used) return used;
        db.HallAliases.Add(new HallAlias { HallId = id, Alias = alias });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await LoadAsync(id, ct) is { } dto ? dto : NotFound();
    }

    [ProducesResponseType(StatusCodes.Status200OK)]
    [Authorize(Policy = Policies.Admin)]
    [HttpDelete("{id:int}/aliases/{alias}")]
    public async Task<ActionResult<HallDetailDto>> RemoveAlias(int id, string alias, CancellationToken ct)
    {
        alias = this.AliasFromUrl(alias);
        var entry = await db.HallAliases.SingleOrDefaultAsync(a => a.HallId == id && a.Alias == alias, ct);
        if (entry is null) return NotFound();
        db.HallAliases.Remove(entry);
        await db.SaveChangesAsync(ct);
        return await LoadAsync(id, ct) is { } dto ? dto : NotFound();
    }

    private async Task<HallDetailDto?> LoadAsync(int id, CancellationToken ct) =>
        await db.Halls.AsNoTracking().Where(h => h.Id == id)
            .Select(h => new HallDetailDto(h.Id, h.Code, h.Capacity, h.HasComputers, h.Equipment, h.IsActive,
                h.Aliases.OrderBy(a => a.Alias).Select(a => a.Alias).ToArray(), h.Building))
            .SingleOrDefaultAsync(ct);
}
