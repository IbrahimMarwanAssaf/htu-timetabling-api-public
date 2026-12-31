using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Auth;
using Timetabling.Api.Controllers.Management;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import;

namespace Timetabling.Api.Controllers;

/// <summary>
/// The instructor's own preference form (FR-048, D-25, D-29, D-55, D-83): ticked courses, preferred slots, Saturday,
/// priority and unavailable times, editable until the administrator's deadline. The instructor is always the one linked to
/// the signed-in account and never comes from the request, so nobody can read or write another instructor's form.
/// </summary>
[Authorize(Policy = Policies.Instructor)]
[ApiController]
[Route("api/my/preference-forms")]
public class MyPreferenceFormsController(TimetablingDbContext db) : ControllerBase
{
    /// <summary>One form with a deadline. <c>SubmittedAt</c> is null until the instructor sent this form.</summary>
    public sealed record MyFormSummaryDto(int TermId, string TermName, DateTimeOffset Deadline, bool IsOpen, DateTimeOffset? SubmittedAt);

    /// <summary>
    /// A timetabled course offered in the term. <c>RemovedByAdmin</c>: ticking it asks the administrator, it does not make
    /// the instructor eligible (D-55).
    /// </summary>
    public sealed record MyFormCourseDto(int CourseGroupId, string Label, string Title, bool Ticked, bool RemovedByAdmin);

    /// <summary>Pending: asked for in the form, without any effect. Approved: hard (HC-006, D-25).</summary>
    public enum UnavailableTimeStatus { Pending = 1, Approved = 2, Rejected = 3 }

    public sealed record MyUnavailableTimeDto(TeachingDays Day, int Slot, UnavailableTimeStatus Status);

    /// <summary>
    /// The form with the stored answers. <c>CarriedFromTerm</c>: the answers shown are from that earlier term and the
    /// instructor has not answered this form yet (D-55). <c>OkWithSaturday</c> and <c>Priority</c> are null when there are no
    /// stored answers at all: a default would look like an answer nobody gave (DATA-005).
    /// </summary>
    public sealed record MyFormDto(
        int TermId, string TermName, DateTimeOffset Deadline, bool IsOpen, DateTimeOffset? SubmittedAt, string? CarriedFromTerm,
        List<MyFormCourseDto> Courses, int[] PreferredSlots, bool? OkWithSaturday, PreferencePriority? Priority,
        List<MyUnavailableTimeDto> UnavailableTimes);

    /// <summary>All answers at once; what is not in a list is no longer chosen.</summary>
    public sealed record MyFormRequest(
        [Required] List<int>? CourseGroupIds,
        [Required] List<int>? PreferredSlots,
        [Required] bool? OkWithSaturday,
        [Required, EnumDataType(typeof(PreferencePriority))] PreferencePriority? Priority,
        [Required] List<UnavailableTimesController.UnavailableTimeDto>? UnavailableTimes);

    /// <summary>The forms with a deadline, open or past, latest term first.</summary>
    [HttpGet]
    [ProducesResponseType<List<MyFormSummaryDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<MyFormSummaryDto>>> List(CancellationToken ct)
    {
        if (await InstructorAsync(ct) is not { } me) return Forbid();
        var now = DateTimeOffset.UtcNow;
        var sent = await db.InstructorPreferences.AsNoTracking().Where(p => p.InstructorId == me.Id)
            .ToDictionaryAsync(p => p.TermId, p => p.SubmittedAt, ct);
        return (await db.Terms.AsNoTracking().Where(t => t.PreferenceDeadline != null)
                .OrderByDescending(t => t.AcademicYearStart).ThenByDescending(t => t.Kind).ToListAsync(ct))
            .Select(t => new MyFormSummaryDto(t.Id, t.Name, t.PreferenceDeadline!.Value, t.PreferenceFormIsOpen(now), sent.GetValueOrDefault(t.Id)))
            .ToList();
    }

    /// <summary>The form of one term. 404 when the administrator set no deadline for it.</summary>
    [HttpGet("{termId:int}")]
    [ProducesResponseType<MyFormDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
    public async Task<ActionResult<MyFormDto>> Get(int termId, CancellationToken ct)
    {
        if (await InstructorAsync(ct) is not { } me) return Forbid();
        return await db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Id == termId && t.PreferenceDeadline != null, ct) is { } term
            ? await LoadAsync(me.Id, term, ct)
            : NotFound();
    }

    /// <summary>
    /// Sends the form, or changes it until the deadline (D-29); 409 after that or when the form is closed. It replaces the
    /// instructor's earlier and carried-over answers and ticks; taught-before and admin-allowed courses stay (D-55). A new
    /// unavailable time waits for the administrator; a waiting one that is left out is withdrawn. An approved one always stays:
    /// only the administrator removes it (D-25).
    /// </summary>
    [HttpPut("{termId:int}")]
    [ProducesResponseType<MyFormDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ManagementResults.ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
    public async Task<ActionResult<MyFormDto>> Send(int termId, MyFormRequest request, CancellationToken ct)
    {
        if (await InstructorAsync(ct) is not { } me) return Forbid();

        // The locks come first, so the deadline can't move and the same instructor can't save twice at once.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockDeadlineAsync(termId, ct);
        await db.LockInstructorAnswersAsync(me.Id, ct);
        if (await db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Id == termId, ct) is not { } term) return NotFound();
        var now = DateTimeOffset.UtcNow;
        if (!term.PreferenceFormIsOpen(now))
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "The form is closed.", detail: term.PreferenceDeadline is null
                ? $"The form for {term.Name} is closed. Nothing was saved."
                : $"The deadline of the form for {term.Name} has passed. Nothing was saved (D-29).");
        if (!me.IsActive)
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Not in planning.",
                detail: "You are not in the current planning, so the form can't be sent. Please contact the administrator.");

        var slots = await db.TimeSlots.CountAsync(ct);
        foreach (var slot in request.PreferredSlots!.Where(s => s < 1 || s > slots).Distinct())
            ModelState.AddModelError(nameof(request.PreferredSlots), $"Slot {slot} does not exist; use 1 to {slots}.");
        var offered = (await Offered(termId).Select(g => g.Id).ToListAsync(ct)).ToHashSet();
        foreach (var id in request.CourseGroupIds!.Distinct().Where(id => !offered.Contains(id)))
            ModelState.AddModelError(nameof(request.CourseGroupIds), $"Course {id} is not on the form of {term.Name}.");
        var wanted = PreferenceFormChecks.Times(request.UnavailableTimes!, slots, nameof(request.UnavailableTimes), ModelState);
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        var answers = await FormAnswers.ReplaceAsync(db, me, termId, ct);
        foreach (var id in request.CourseGroupIds!.Distinct()) answers.Tick(id);
        db.InstructorPreferences.Add(new InstructorPreference
        {
            InstructorId = me.Id, TermId = termId, PreferredSlots = [.. request.PreferredSlots!.Distinct().Order()],
            OkWithSaturday = request.OkWithSaturday!.Value, Priority = request.Priority!.Value, SubmittedAt = now,
        });

        var stored = await db.InstructorUnavailabilities.Where(u => u.InstructorId == me.Id && u.TermId == termId).ToListAsync(ct);
        // D-25: what the administrator approved or entered is theirs to remove, so only a waiting request can be withdrawn here.
        db.InstructorUnavailabilities.RemoveRange(stored.Where(u => !u.Approved && !u.Rejected && !wanted.Contains((u.Day, u.SlotIndex))));
        foreach (var u in stored.Where(u => u.Rejected && wanted.Contains((u.Day, u.SlotIndex)))) u.Rejected = false;   // D-84: asked for again
        db.InstructorUnavailabilities.AddRange(wanted.Except(stored.Select(u => (Day: u.Day, Slot: u.SlotIndex))).Select(t => new InstructorUnavailability
        {
            InstructorId = me.Id, TermId = termId, Day = t.Day, SlotIndex = t.Slot, Approved = false,   // D-25: only the administrator approves
        }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await LoadAsync(me.Id, term, ct);
    }

    /// <summary>The instructor linked to the signed-in account (FR-049); null when there is none.</summary>
    private async Task<Instructor?> InstructorAsync(CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return await db.Users.Where(u => u.Id == userId).Select(u => u.Instructor).SingleOrDefaultAsync(ct);
    }

    /// <summary>The courses on the form: timetabled (D-08), offered in the term and taught by SCI (HC-029).</summary>
    private IQueryable<CourseGroup> Offered(int termId) =>
        db.Offerings.Where(o => o.TermId == termId && o.CourseGroup!.IsTimetabled && !o.CourseGroup.IsPlaceholder
            && (!o.Sections.Any() || o.Sections.Any(s => s.IsActive)))   // not when all its sections are inactive (D-83)
            .Select(o => o.CourseGroup!);

    private async Task<MyFormDto> LoadAsync(int instructorId, Term term, CancellationToken ct)
    {
        var answers = await db.InstructorPreferences.AsNoTracking().SingleOrDefaultAsync(p => p.InstructorId == instructorId && p.TermId == term.Id, ct);
        var carriedFrom = answers?.CarriedFromTermId is { } from ? await db.Terms.Where(t => t.Id == from).Select(t => t.Name).SingleAsync(ct) : null;
        var ticked = (await db.Eligibilities
            .Where(e => e.InstructorId == instructorId && e.TermId == term.Id && e.Source == EligibilitySource.Ticked)
            .Select(e => e.CourseGroupId).ToListAsync(ct)).ToHashSet();
        var removed = await db.RemovedImportItems.AsNoTracking()
            .Where(r => r.Kind == RemovedItemKind.EligibleCourse && r.InstructorId == instructorId && r.TermId == term.Id)
            .ToDictionaryAsync(r => r.CourseGroupId, r => r.TickedInForm, ct);
        var courses = (await Offered(term.Id).OrderBy(g => g.Label).Select(g => new { g.Id, g.Label, g.Title }).ToListAsync(ct))
            .Select(g => new MyFormCourseDto(g.Id, g.Label, g.Title, ticked.Contains(g.Id) || removed.GetValueOrDefault(g.Id), removed.ContainsKey(g.Id)))
            .ToList();
        var times = (await db.InstructorUnavailabilities.AsNoTracking()
                .Where(u => u.InstructorId == instructorId && u.TermId == term.Id).ToListAsync(ct))
            .GroupBy(u => (u.Day, u.SlotIndex)).OrderBy(g => g.Key.Day).ThenBy(g => g.Key.SlotIndex)
            .Select(g => new MyUnavailableTimeDto(g.Key.Day, g.Key.SlotIndex,
                g.Any(u => u.Approved) ? UnavailableTimeStatus.Approved
                : g.All(u => u.Rejected) ? UnavailableTimeStatus.Rejected : UnavailableTimeStatus.Pending)).ToList();
        return new MyFormDto(term.Id, term.Name, term.PreferenceDeadline!.Value, term.PreferenceFormIsOpen(DateTimeOffset.UtcNow),
            answers?.SubmittedAt, carriedFrom, courses, answers?.PreferredSlots.ToArray() ?? [], answers?.OkWithSaturday,
            answers?.Priority, times);
    }
}
