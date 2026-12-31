using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Auth;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Api.Controllers.Management;

/// <summary>
/// The administrator's side of the instructor form (FR-048, D-25, D-29, D-55, D-83): the deadline, who has answered, and the
/// decision on the unavailable times the instructors ask for. Only an approved time is hard (HC-006).
/// </summary>
[ApiController]
[Route("api/terms/{termId:int}")]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ManagementResults.ProblemJson)]
public partial class PreferenceAnswersController(TimetablingDbContext db) : ControllerBase
{
    /// <summary>Without a deadline the form is closed.</summary>
    public sealed record PreferenceFormDto(int TermId, string TermName, DateTimeOffset? Deadline, bool IsOpen);

    /// <summary>
    /// <c>Deadline</c>: ISO date and time with an offset ("2026-12-24T16:00:00+03:00" or "…Z"); null closes the form. The
    /// offset is needed because the server may run in another time zone. <c>Confirm</c>: see <c>PUT</c>.
    /// </summary>
    public sealed record PreferenceDeadlineRequest
    {
        public string? Deadline { get; init { field = value; HasDeadline = true; } }
        /// <summary>False when the body has no deadline field: a mistake, which must not close the form.</summary>
        [JsonIgnore] public bool HasDeadline { get; private init; }
        public bool Confirm { get; init; }
    }

    /// <summary>
    /// Submitted: sent in the system. Imported: from the Google Form file. CarriedOver: from an earlier term, not answered
    /// yet (D-55). None: no answers.
    /// </summary>
    public enum PreferenceAnswerStatus { Submitted = 1, CarriedOver = 2, Imported = 3, None = 4 }

    public sealed record TickedButRemovedDto(int CourseGroupId, string Label);

    /// <summary><c>TickedButRemoved</c>: courses the form ticks and the administrator had removed; they were not added (D-55).</summary>
    public sealed record PreferenceAnswerDto(
        int InstructorId, string InstructorName, PreferenceAnswerStatus Status, DateTimeOffset? SubmittedAt, string? CarriedFromTerm,
        List<UnavailableTimesController.UnavailableTimeDto> PendingUnavailable, List<TickedButRemovedDto> TickedButRemoved);

    /// <summary>The pending times to approve and to reject; pending times in neither list stay pending. <c>Confirm</c>: see the endpoint.</summary>
    public sealed record UnavailableTimesDecisionRequest(
        [Required] List<UnavailableTimesController.UnavailableTimeDto>? Approve,
        [Required] List<UnavailableTimesController.UnavailableTimeDto>? Reject,
        bool Confirm = false);

    /// <summary>A stored version whose evaluation the change affects (<c>affectedVersions</c> of the 409, D-83).</summary>
    public sealed record AffectedVersionDto(Guid Id, string Name, VersionStatus Status);

    /// <summary>The form's deadline and whether it is open (D-29).</summary>
    [Authorize(Policy = Policies.AdminDeanOrInstructor)]
    [HttpGet("preference-form")]
    [ProducesResponseType<PreferenceFormDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PreferenceFormDto>> GetForm(int termId, CancellationToken ct) =>
        await db.Terms.AsNoTracking().SingleOrDefaultAsync(t => t.Id == termId, ct) is { } term ? ToDto(term) : NotFound();

    /// <summary>
    /// Opens the form until the deadline, moves the deadline, or closes the form (null). Evaluation is computed live, so
    /// answers sent to an open form change the preference figures (A3, A4) of the term's stored versions. Opening a closed
    /// form is therefore refused with 409 and <c>affectedVersions</c> until it is sent again with <c>confirm: true</c> (D-83).
    /// </summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpPut("preference-form")]
    [ProducesResponseType<PreferenceFormDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ManagementResults.ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
    public async Task<ActionResult<PreferenceFormDto>> SetDeadline(int termId, PreferenceDeadlineRequest request, CancellationToken ct)
    {
        if (await db.Terms.FindAsync([termId], ct) is not { } term) return NotFound();
        var now = DateTimeOffset.UtcNow;
        DateTimeOffset? deadline = null;
        if (!request.HasDeadline)
        {
            ModelState.AddModelError(nameof(request.Deadline), "The deadline is missing. Send null to close the form.");
            return ValidationProblem(ModelState);
        }
        if (request.Deadline is { } text)
        {
            if (!WithOffset().IsMatch(text) || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                ModelState.AddModelError(nameof(request.Deadline), "Use an ISO date and time with an offset, for example 2026-12-24T16:00:00+03:00.");
            else if (parsed <= now)
                ModelState.AddModelError(nameof(request.Deadline), "The deadline must be in the future. Send null to close the form.");
            else deadline = parsed.ToUniversalTime();
            if (!ModelState.IsValid) return ValidationProblem(ModelState);
        }

        if (deadline is not null && !term.PreferenceFormIsOpen(now) && !request.Confirm
            && await AffectedAsync(db.TimetableVersions.Where(v => v.TermId == termId), ct) is { Count: > 0 } affected)
            return NeedsConfirmation(affected, $"{term.Name} has stored timetable versions. Answers sent to the open form change their preference figures (A3, A4).");

        term.PreferenceDeadline = deadline;
        await db.SaveChangesAsync(ct);
        return ToDto(term);
    }

    /// <summary>
    /// Every active instructor: whether they answered, the unavailable times that wait for a decision, and ticked courses
    /// that were not added (D-55).
    /// </summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpGet("preference-answers")]
    [ProducesResponseType<List<PreferenceAnswerDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<PreferenceAnswerDto>>> GetAnswers(int termId, CancellationToken ct)
    {
        var terms = await db.Terms.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        if (!terms.ContainsKey(termId)) return NotFound();
        var answers = await db.InstructorPreferences.AsNoTracking().Where(p => p.TermId == termId).ToDictionaryAsync(p => p.InstructorId, ct);
        var pending = (await db.InstructorUnavailabilities.AsNoTracking().Where(u => u.TermId == termId && !u.Approved && !u.Rejected).ToListAsync(ct))
            .OrderBy(u => u.Day).ThenBy(u => u.SlotIndex)
            .ToLookup(u => u.InstructorId, u => new UnavailableTimesController.UnavailableTimeDto(u.Day, u.SlotIndex));
        var refused = (await (from r in db.RemovedImportItems
                              where r.Kind == RemovedItemKind.EligibleCourse && r.TermId == termId && r.TickedInForm
                              join g in db.CourseGroups on r.CourseGroupId equals g.Id
                              orderby g.Label
                              select new { r.InstructorId, g.Id, g.Label }).ToListAsync(ct))
            .ToLookup(x => x.InstructorId, x => new TickedButRemovedDto(x.Id, x.Label));
        return (await db.Instructors.AsNoTracking().Where(i => i.IsActive).OrderBy(i => i.Name).Select(i => new { i.Id, i.Name }).ToListAsync(ct))
            .Select(i =>
            {
                var p = answers.GetValueOrDefault(i.Id);
                var status = p is null ? PreferenceAnswerStatus.None
                    : p.CarriedFromTermId is not null ? PreferenceAnswerStatus.CarriedOver
                    : p.SubmittedAt is not null ? PreferenceAnswerStatus.Submitted : PreferenceAnswerStatus.Imported;
                return new PreferenceAnswerDto(i.Id, i.Name, status, p?.SubmittedAt, p?.CarriedFromTermId is { } from ? terms[from] : null,
                    pending[i.Id].Distinct().ToList(), refused[i.Id].ToList());
            }).ToList();
    }

    /// <summary>
    /// Approves and rejects unavailable times an instructor asked for (D-25). An approved time is hard from then on
    /// (HC-006); a rejected one stays on the instructor's form as not approved (D-84). 409, changing nothing, when a time no longer waits for a decision, for example
    /// because the instructor withdrew it; and 409 with <c>affectedVersions</c> when a stored version has the instructor
    /// teaching at an approved time, until the request is sent again with <c>confirm: true</c> (D-83).
    /// </summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpPost("preference-answers/{instructorId:int}/unavailable-times/decision")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ManagementResults.ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ManagementResults.ProblemJson)]
    public async Task<IActionResult> Decide(int termId, int instructorId, UnavailableTimesDecisionRequest request, CancellationToken ct)
    {
        if (!await db.Terms.AnyAsync(t => t.Id == termId, ct)
            || await db.Instructors.AsNoTracking().SingleOrDefaultAsync(i => i.Id == instructorId, ct) is not { } instructor) return NotFound();
        var slots = await db.TimeSlots.CountAsync(ct);
        var approve = PreferenceFormChecks.Times(request.Approve!, slots, nameof(request.Approve), ModelState);
        var reject = PreferenceFormChecks.Times(request.Reject!, slots, nameof(request.Reject), ModelState);
        foreach (var (day, slot) in approve.Intersect(reject))
            ModelState.AddModelError(nameof(request.Reject), $"{day} slot {slot} is in both lists.");
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockInstructorAnswersAsync(instructorId, ct);
        var pending = await db.InstructorUnavailabilities
            .Where(u => u.InstructorId == instructorId && u.TermId == termId && !u.Approved && !u.Rejected).ToListAsync(ct);
        var gone = approve.Union(reject).Except(pending.Select(u => (u.Day, u.SlotIndex))).Order().ToList();
        if (gone.Count > 0)
            return this.ConflictProblem($"These times of {instructor.Name} no longer wait for a decision: "
                + $"{string.Join(", ", gone.Select(t => $"{t.Item1} slot {t.Item2}"))}. Nothing was changed; load the answers again.");
        if (approve.Count > 0 && !request.Confirm && await TeachingAtAsync(termId, instructorId, approve, ct) is { Count: > 0 } affected)
            return NeedsConfirmation(affected,
                $"{instructor.Name} teaches at an approved time in stored versions. These would break HC-006 and could not be submitted or published.");

        foreach (var u in pending.Where(u => approve.Contains((u.Day, u.SlotIndex)))) u.Approved = true;
        foreach (var u in pending.Where(u => reject.Contains((u.Day, u.SlotIndex)))) u.Rejected = true;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }

    /// <summary>The term's versions in which the instructor teaches at one of the times, as HC-006 counts it.</summary>
    private async Task<List<AffectedVersionDto>> TeachingAtAsync(
        int termId, int instructorId, HashSet<(TeachingDays Day, int Slot)> times, CancellationToken ct)
    {
        var taught = await (from a in db.Assignments
                            where a.InstructorId == instructorId && db.TimetableVersions.Any(v => v.Id == a.VersionId && v.TermId == termId)
                            join d in db.DayPatterns on a.DayPatternId equals d.Id
                            join o in db.Offerings on a.Section!.OfferingId equals o.Id
                            select new { a.VersionId, d.Days, a.StartSlot, o.CourseGroup!.MeetingSlots }).ToListAsync(ct);
        var ids = taught.Where(a => times.Any(t => a.Days.HasFlag(t.Day) && t.Slot >= a.StartSlot && t.Slot < a.StartSlot + a.MeetingSlots))
            .Select(a => a.VersionId).ToHashSet();
        return await AffectedAsync(db.TimetableVersions.Where(v => ids.Contains(v.Id)), ct);
    }

    private static Task<List<AffectedVersionDto>> AffectedAsync(IQueryable<TimetableVersion> versions, CancellationToken ct) =>
        versions.OrderBy(v => v.CreatedAt).Select(v => new AffectedVersionDto(v.Id, v.Name, v.Status)).ToListAsync(ct);

    /// <summary>409 with the list of versions; the same request with <c>confirm: true</c> goes through (D-83).</summary>
    private ObjectResult NeedsConfirmation(List<AffectedVersionDto> affected, string why)
    {
        var result = Problem(statusCode: StatusCodes.Status409Conflict, title: "Stored versions are affected.",
            detail: $"{why} Send the request again with confirm: true to go on.");
        ((ProblemDetails)result.Value!).Extensions["affectedVersions"] = affected;
        return result;
    }

    private static PreferenceFormDto ToDto(Term t) => new(t.Id, t.Name, t.PreferenceDeadline, t.PreferenceFormIsOpen(DateTimeOffset.UtcNow));

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}.*(Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex WithOffset();
}
