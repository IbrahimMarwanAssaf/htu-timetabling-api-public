using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Auth;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Api.Controllers.Management;

/// <summary>
/// The unavailable times of an instructor in one term (FE-05, FR-013, HC-006, D-25). They are hard: no section of this
/// instructor may be placed there, by a solver or in a version that is submitted. The administrator enters them, which
/// is also their approval (D-25). Preferred times are something else: they are soft and come from the form (SC-001).
/// They belong to one term and are not carried over to a new one (D-55). Times an instructor asked for in the form and that
/// wait for a decision are not in this list (FR-048, D-83); <see cref="PreferenceAnswersController"/> shows and decides them.
/// </summary>
[Authorize(Policy = Policies.Admin)]
[ApiController]
[Route("api/instructors/{id:int}/unavailable-times")]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ManagementResults.ProblemJson)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
public class UnavailableTimesController(TimetablingDbContext db) : ControllerBase
{
    /// <summary>One weekday (<c>Sat</c> … <c>Thu</c>) and one time slot (<c>index</c> of <c>GET /api/time-grid</c>).</summary>
    public sealed record UnavailableTimeDto([Required] TeachingDays? Day, [Required] int? Slot);

    /// <summary>All unavailable times of the instructor in the term: what is not in the list is available again.</summary>
    public sealed record UnavailableTimesRequest([Required] int? TermId, [Required] List<UnavailableTimeDto>? Times);

    /// <summary>The unavailable times in the order of the week; an empty list when there are none.</summary>
    [HttpGet]
    [ProducesResponseType<List<UnavailableTimeDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<UnavailableTimeDto>>> Get(int id, [FromQuery, Required] int? termId, CancellationToken ct)
    {
        if (!await db.Instructors.AnyAsync(i => i.Id == id, ct) || !await db.Terms.AnyAsync(t => t.Id == termId, ct)) return NotFound();
        return await ListAsync(id, termId!.Value, ct);
    }

    /// <summary>
    /// Replaces the whole list, so adding, removing and clearing are the same request. Existing versions keep their
    /// placements; their evaluation counts the new times at once (HC-006). A pending request of the instructor for a time
    /// that is not in the list stays pending; one that is in the list is approved, because the administrator entered it.
    /// </summary>
    [HttpPut]
    [ProducesResponseType<List<UnavailableTimeDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<UnavailableTimeDto>>> Replace(int id, UnavailableTimesRequest request, CancellationToken ct)
    {
        if (!await db.Instructors.AnyAsync(i => i.Id == id, ct)) return NotFound();
        if (!await db.Terms.AnyAsync(t => t.Id == request.TermId, ct))
            ModelState.AddModelError(nameof(request.TermId), $"Term {request.TermId} does not exist.");
        var wanted = PreferenceFormChecks.Times(request.Times!, await db.TimeSlots.CountAsync(ct), nameof(request.Times), ModelState);
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockInstructorAnswersAsync(id, ct);
        var stored = await db.InstructorUnavailabilities.Where(u => u.InstructorId == id && u.TermId == request.TermId).ToListAsync(ct);
        db.InstructorUnavailabilities.RemoveRange(stored.Where(u => u.Approved && !wanted.Contains((u.Day, u.SlotIndex))));
        foreach (var u in stored.Where(u => wanted.Contains((u.Day, u.SlotIndex)))) (u.Approved, u.Rejected) = (true, false);   // D-25: the administrator entered it
        db.InstructorUnavailabilities.AddRange(wanted.Except(stored.Select(u => (Day: u.Day, Slot: u.SlotIndex)))
            .Select(t => new InstructorUnavailability { InstructorId = id, TermId = request.TermId!.Value, Day = t.Day, SlotIndex = t.Slot, Approved = true }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await ListAsync(id, request.TermId!.Value, ct);
    }

    private async Task<List<UnavailableTimeDto>> ListAsync(int id, int termId, CancellationToken ct) =>
        (await db.InstructorUnavailabilities.AsNoTracking().Where(u => u.InstructorId == id && u.TermId == termId && u.Approved)
            .Select(u => new { u.Day, u.SlotIndex }).Distinct().ToListAsync(ct))
        .OrderBy(u => u.Day).ThenBy(u => u.SlotIndex).Select(u => new UnavailableTimeDto(u.Day, u.SlotIndex)).ToList();
}
