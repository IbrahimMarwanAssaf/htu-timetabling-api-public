using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Auth;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver.Evaluation;

namespace Timetabling.Api.Controllers;

/// <summary>
/// Approval workflow of a timetable version (D-30, D-51, FR-044, FR-059):
/// Draft → (Admin submits) Under review → (Dean approves) Approved → (Admin publishes) Published → Superseded when a
/// newer version of the term is published; the Dean can return a version under review to Draft with a comment.
/// Any other change is 409. The imported manual draft can't be submitted, only a copy of it (D-54). A version the role may not see is 404. Each change is kept in the history (who, when,
/// comment).
/// </summary>
[ApiController]
[Route("api/versions/{id:guid}")]
[Authorize(Policy = Policies.AdminOrDean)]
public class VersionWorkflowController(TimetablingDbContext db) : ControllerBase
{
    private const string ProblemJson = "application/problem+json";

    /// <summary>Optional comment, kept in the history.</summary>
    public sealed record StatusChangeRequest([MaxLength(2000)] string? Comment);

    /// <summary>The Dean's comment is required: it tells the administrator what to change (D-51).</summary>
    public sealed record ReturnRequest([Required, MaxLength(2000)] string? Comment);

    public sealed record StatusChangeDto(Guid VersionId, VersionStatus From, VersionStatus To, string ChangedBy, DateTimeOffset ChangedAt, string? Comment);

    public sealed record UnassignedSectionDto(int SectionId, string Label, int SectionNumber);

    /// <summary>
    /// The saved change. <c>UnassignedSections</c> (sections without an instructor, allowed but shown for review, D-51,
    /// FR-058) is filled by submit and publish, null otherwise. <c>SupersededVersionId</c> is the version that publish
    /// replaced, if any.
    /// </summary>
    public sealed record StatusChangeResultDto(StatusChangeDto Change, List<UnassignedSectionDto>? UnassignedSections, Guid? SupersededVersionId);

    /// <summary>Draft → Under review, by the administrator. 422 with the rule IDs while any hard rule is violated (D-51); 409 for the imported draft (D-54) and for a version with a deactivated section (D-52, D-83).</summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpPost("submit")]
    [ProducesResponseType<StatusChangeResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity, ProblemJson)]
    public Task<ActionResult<StatusChangeResultDto>> Submit(Guid id, StatusChangeRequest? request, CancellationToken ct) =>
        ChangeAsync(id, VersionStatus.Draft, VersionStatus.UnderReview, request?.Comment, checkRules: true, ct);

    /// <summary>Under review → Draft, by the Dean, with a comment (D-51). The Dean no longer sees the version until it is submitted again.</summary>
    [Authorize(Policy = Policies.Dean)]
    [HttpPost("return")]
    [ProducesResponseType<StatusChangeResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ProblemJson)]
    public Task<ActionResult<StatusChangeResultDto>> Return(Guid id, ReturnRequest request, CancellationToken ct) =>
        ChangeAsync(id, VersionStatus.UnderReview, VersionStatus.Draft, request.Comment, checkRules: false, ct);

    /// <summary>Under review → Approved, by the Dean (D-51).</summary>
    [Authorize(Policy = Policies.Dean)]
    [HttpPost("approve")]
    [ProducesResponseType<StatusChangeResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ProblemJson)]
    public Task<ActionResult<StatusChangeResultDto>> Approve(Guid id, StatusChangeRequest? request, CancellationToken ct) =>
        ChangeAsync(id, VersionStatus.UnderReview, VersionStatus.Approved, request?.Comment, checkRules: false, ct);

    /// <summary>
    /// Approved → Published, by the administrator; the term's previous Published version becomes Superseded in the same
    /// transaction (D-51). The hard rules are checked again, because halls, limits or course data may have changed since
    /// the submission and a published timetable must have no hard violation (BR-002): 422 as in submit. 409 while it has a deactivated section (D-52, D-83).
    /// </summary>
    [Authorize(Policy = Policies.Admin)]
    [HttpPost("publish")]
    [ProducesResponseType<StatusChangeResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, ProblemJson)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity, ProblemJson)]
    public Task<ActionResult<StatusChangeResultDto>> Publish(Guid id, StatusChangeRequest? request, CancellationToken ct) =>
        ChangeAsync(id, VersionStatus.Approved, VersionStatus.Published, request?.Comment, checkRules: true, ct);

    /// <summary>All status changes of a version, oldest first (D-51), for the administrator and the Dean.</summary>
    [HttpGet("history")]
    [ProducesResponseType<List<StatusChangeDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, ProblemJson)]
    public async Task<ActionResult<List<StatusChangeDto>>> GetHistory(Guid id, CancellationToken ct)
    {
        if (!await db.TimetableVersions.VisibleTo(User).AnyAsync(v => v.Id == id, ct)) return NotFound();
        return await db.VersionStatusChanges.AsNoTracking().Where(c => c.VersionId == id).OrderBy(c => c.Id)
            .Select(c => new StatusChangeDto(c.VersionId, c.From, c.To, c.ChangedBy, c.ChangedAt, c.Comment)).ToListAsync(ct);
    }

    private async Task<ActionResult<StatusChangeResultDto>> ChangeAsync(Guid id, VersionStatus from, VersionStatus to, string? comment,
        bool checkRules, CancellationToken ct)
    {
        // One transaction: an early return rolls everything back.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var termId = await db.TimetableVersions.Where(v => v.Id == id).Select(v => (int?)v.TermId).SingleOrDefaultAsync(ct);
        if (termId is null) return NotFound();
        if (to == VersionStatus.Published) await db.LockTermForPublishAsync(termId.Value, ct);
        await db.LockForStatusChangeAsync(id, ct);

        // Read after the lock: when two people act at once, the second one sees the new status and gets 404 or 409.
        var version = await db.TimetableVersions.VisibleTo(User).SingleOrDefaultAsync(v => v.Id == id, ct);
        if (version is null) return NotFound();
        if (version.Status != from)
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "The version is not in the right status.",
                detail: $"Version '{version.Name}' is {version.Status}; only a version that is {from} can become {to} (D-51).");

        if (to == VersionStatus.UnderReview && version.Origin == VersionOrigin.Import)   // D-54
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "The imported draft cannot be submitted.",
                detail: $"Version '{version.Name}' is the imported manual draft, which cannot be submitted (D-54). Use 'Copy as Manual draft' and submit the copy.");

        List<UnassignedSectionDto>? unassigned = null;
        if (checkRules)
        {
            if (await InactiveSectionsAsync(version, to, ct) is { } inactive) return inactive;
            // The shared evaluator (NFR-006) checks every hard rule, whatever the template.
            var builder = new ProblemInstanceBuilder(db);
            var evaluation = Evaluator.Default().Evaluate(await builder.BuildForVersionAsync(version.TermId, null, id, ct), await builder.LoadVersionAsync(id, ct));
            if (!evaluation.IsFeasible) return HardViolations(version, to, evaluation);
            var ids = evaluation.UnassignedSectionIds;
            unassigned = await db.Sections.AsNoTracking().Where(s => ids.Contains(s.Id))
                .Join(db.Offerings, s => s.OfferingId, o => o.Id, (s, o) => new { s.Id, o.CourseGroup!.Label, s.Number })
                .OrderBy(x => x.Label).ThenBy(x => x.Number)
                .Select(x => new UnassignedSectionDto(x.Id, x.Label, x.Number)).ToListAsync(ct);
        }

        var now = DateTimeOffset.UtcNow;
        Guid? superseded = null;
        if (to == VersionStatus.Published
            && await db.TimetableVersions.SingleOrDefaultAsync(v => v.TermId == version.TermId && v.Status == VersionStatus.Published, ct) is { } previous)
        {
            Record(previous, VersionStatus.Superseded, now, null);
            await db.SaveChangesAsync(ct);   // saved first: the unique index allows one Published version per term
            superseded = previous.Id;
        }
        var change = Record(version, to, now, string.IsNullOrWhiteSpace(comment) ? null : comment.Trim());
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new StatusChangeResultDto(
            new StatusChangeDto(id, change.From, change.To, change.ChangedBy, change.ChangedAt, change.Comment), unassigned, superseded);
    }

    /// <summary>
    /// 409 when the version has a deactivated section (D-52, D-83): a cancelled section must not reach the Dean or the published
    /// timetable, and it breaks no rule, so the evaluator can't report it. The sections are in <c>inactiveSections</c>.
    /// </summary>
    private async Task<ObjectResult?> InactiveSectionsAsync(TimetableVersion version, VersionStatus to, CancellationToken ct)
    {
        var sections = await db.Assignments.AsNoTracking().Where(a => a.VersionId == version.Id && !a.Section!.IsActive)
            .Join(db.Offerings, a => a.Section!.OfferingId, o => o.Id, (a, o) => new { a.SectionId, o.CourseGroup!.Label, a.Section!.Number })
            .OrderBy(x => x.Label).ThenBy(x => x.Number)
            .Select(x => new UnassignedSectionDto(x.SectionId, x.Label, x.Number)).ToListAsync(ct);
        if (sections.Count == 0) return null;
        var pd = ProblemDetailsFactory.CreateProblemDetails(HttpContext, StatusCodes.Status409Conflict,
            title: "The version has deactivated sections.",
            detail: $"Version '{version.Name}' cannot become {to}, because it has {sections.Count} deactivated section(s): " +
                    $"{string.Join(", ", sections.Select(s => $"{s.Label} {s.SectionNumber}"))} (D-52). Reactivate them on the Offering screen, " +
                    "or use 'Copy as Manual draft' or 'Re-optimise from this version', which leave them out.");
        pd.Extensions["inactiveSections"] = sections;
        return new ObjectResult(pd) { StatusCode = pd.Status, ContentTypes = { ProblemJson } };
    }

    /// <summary>Sets the status and adds the history row together, so no change goes unrecorded (D-51).</summary>
    private VersionStatusChange Record(TimetableVersion version, VersionStatus to, DateTimeOffset at, string? comment)
    {
        var change = new VersionStatusChange
        {
            VersionId = version.Id, From = version.Status, To = to, ChangedBy = User.Identity!.Name!, ChangedAt = at, Comment = comment,
        };
        version.Status = to;
        db.VersionStatusChanges.Add(change);
        return change;
    }

    /// <summary>422: the rule IDs in <c>ruleIds</c> and each violation in <c>violations</c> (D-51, BR-002, NFR-014).</summary>
    private ObjectResult HardViolations(TimetableVersion version, VersionStatus to, EvaluationResult evaluation)
    {
        var ruleIds = evaluation.HardViolations.Select(v => v.RuleId).Distinct().Order(StringComparer.Ordinal).ToList();
        var pd = ProblemDetailsFactory.CreateProblemDetails(HttpContext, StatusCodes.Status422UnprocessableEntity,
            title: "The version has hard-rule violations.",
            detail: $"Version '{version.Name}' cannot become {to}: {evaluation.HardViolations.Count} hard violation(s) of {string.Join(", ", ruleIds)} (D-51, BR-002).");
        pd.Extensions["ruleIds"] = ruleIds;
        pd.Extensions["violations"] = evaluation.HardViolations.Select(VersionsController.ToViolationDto).ToList();
        return new ObjectResult(pd) { StatusCode = pd.Status, ContentTypes = { ProblemJson } };
    }
}
