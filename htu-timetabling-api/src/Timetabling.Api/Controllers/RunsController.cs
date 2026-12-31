using Microsoft.AspNetCore.Authorization;
using Timetabling.Api.Auth;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Timetabling.Api.Runs;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Solver.Evaluation;

namespace Timetabling.Api.Controllers;

/// <summary>
/// Optimisation runs (FR-060, D-34, D-36): start a CP-SAT or GA run in the background, poll its progress and ETA,
/// cancel it. Runs execute one at a time; each finished run saves its timetable as a new Draft version and records
/// its wall time (NFR-002, acceptance measure A6 of §19.1).
/// </summary>
[Authorize(Policy = Policies.Admin)]
[ApiController]
[Route("api/runs")]
public class RunsController(TimetablingDbContext db, RunQueue queue, IOptions<SolverDefaults> defaults) : ControllerBase
{
    /// <summary>
    /// Start request. Omitted values take the <c>Solver</c> defaults (600 s, 8 workers, seed 1). <c>BaseVersionId</c>
    /// re-optimises from a version of the same term (FR-034): its locked times, halls and instructors stay fixed
    /// (HC-014) and its timetable is the starting hint; without it the term's imported version is used.
    /// <c>ChangeWeight</c> is the cost of one changed time, hall or instructor against that version (SC-013, D-59):
    /// 0–10000, default 500; only allowed together with <c>BaseVersionId</c>. 0 = changes cost nothing.
    /// </summary>
    public sealed record StartRunRequest(
        [Required] int? TermId,
        [Required] RunEngine? Engine,
        int? TemplateId,
        Guid? BaseVersionId,
        [Range(1, SolverDefaults.MaxTimeLimitSeconds)] int? TimeLimitSeconds,
        [Range(1, 64)] int? Workers,
        [Range(0, int.MaxValue)] int? Seed,
        [Range(0, MinimalChange.MaxWeight)] int? ChangeWeight = null);

    /// <summary>
    /// <c>FirstFeasibleSeconds</c> is the time to feasible (RPT-009): seconds from the solver's start to its first timetable
    /// without hard violations, on the same clock as <c>WallSeconds</c>; null if the run found none or ran before it was recorded.
    /// <c>ChangeWeight</c> is null for runs without a base version. For the others, <c>Objective</c> includes the cost
    /// of the changes; <c>GET api/versions/{resultVersionId}/changes</c> gives their number.
    /// </summary>
    public sealed record RunDto(
        Guid Id, int TermId, RunEngine Engine, int? TemplateId, Guid? BaseVersionId, int TimeLimitSeconds, int Workers, int Seed,
        RunStatus Status, string? SolverStatus, string? EngineDetail,
        long? Objective, long? Bound, double? ElapsedSeconds, double? EtaSeconds, int SolutionsFound,
        DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, double? WallSeconds, double? FirstFeasibleSeconds,
        Guid? ResultVersionId, string? ErrorMessage, int? ChangeWeight);

    private IQueryable<RunDto> Dtos(IQueryable<Run> runs) => runs.Select(r => new RunDto(
        r.Id, r.TermId, r.Engine, r.TemplateId, r.BaseVersionId, r.TimeLimitSeconds, r.Workers, r.Seed,
        r.Status, r.SolverStatus, r.EngineDetail,
        r.Objective, r.Bound, r.ElapsedSeconds, r.EtaSeconds, r.SolutionsFound,
        r.CreatedAt, r.StartedAt, r.FinishedAt, r.WallSeconds, r.FirstFeasibleSeconds,
        r.ResultVersion == null ? null : r.ResultVersion.Id, r.ErrorMessage, r.ChangeWeight));

    /// <summary>Runs, newest first; with <c>termId</c>, only that term's.</summary>
    [HttpGet]
    public async Task<List<RunDto>> GetAll([FromQuery] int? termId, CancellationToken ct) =>
        await Dtos(db.Runs.AsNoTracking().Where(r => termId == null || r.TermId == termId).OrderByDescending(r => r.CreatedAt))
            .ToListAsync(ct);

    /// <summary>One run: status, progress (objective, bound, elapsed, ETA, solutions found) and result version. Poll every ~2 s.</summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<RunDto>> Get(Guid id, CancellationToken ct) =>
        await Dtos(db.Runs.AsNoTracking().Where(r => r.Id == id)).SingleOrDefaultAsync(ct) is { } dto ? dto : NotFound();

    /// <summary>
    /// What a run was solved with (FR-046, NFR-010). Both are null while the run is queued, and for runs made before this
    /// was recorded. Equal fingerprints = the same data, locks and starting timetable; the weights are not part of it.
    /// </summary>
    public sealed record RunInputsDto(Guid RunId, IReadOnlyList<RunRule>? Rules, string? DataFingerprint);

    /// <summary>The rules, weights and data fingerprint of one run, as they were when it started.</summary>
    [HttpGet("{id:guid}/inputs")]
    [ProducesResponseType<RunInputsDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RunInputsDto>> GetInputs(Guid id, CancellationToken ct) =>
        await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) is { } r
            ? new RunInputsDto(r.Id, r.Rules, r.DataFingerprint) : NotFound();

    /// <summary>Queues a run (FR-060). It starts when the runs before it have finished.</summary>
    [HttpPost]
    [ProducesResponseType<RunDto>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<RunDto>> Start(StartRunRequest request, CancellationToken ct)
    {
        if (!await db.Terms.AnyAsync(t => t.Id == request.TermId, ct))
            ModelState.AddModelError(nameof(request.TermId), $"Term {request.TermId} does not exist.");
        else if (!await db.Offerings.AnyAsync(o => o.TermId == request.TermId && o.Sections.Any(s => s.IsActive), ct))
            ModelState.AddModelError(nameof(request.TermId), $"Term {request.TermId} has no active sections to schedule.");
        if (request.TemplateId is { } tid && !await db.ConstraintTemplates.AnyAsync(t => t.Id == tid, ct))
            ModelState.AddModelError(nameof(request.TemplateId), $"Template {tid} does not exist.");
        if (request.BaseVersionId is { } bid)
        {
            var baseTerm = await db.TimetableVersions.Where(v => v.Id == bid).Select(v => (int?)v.TermId).SingleOrDefaultAsync(ct);
            if (baseTerm is null) ModelState.AddModelError(nameof(request.BaseVersionId), $"Version {bid} does not exist.");
            else if (baseTerm != request.TermId)
                ModelState.AddModelError(nameof(request.BaseVersionId), $"Version {bid} belongs to term {baseTerm}, not {request.TermId}.");
        }
        else if (request.ChangeWeight is not null)
            ModelState.AddModelError(nameof(request.ChangeWeight),
                "The change weight only applies to 'Re-optimise from this version': give baseVersionId too, or leave it out.");
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        var d = defaults.Value;
        var run = new Run
        {
            Id = Guid.NewGuid(), TermId = request.TermId!.Value, Engine = request.Engine!.Value, TemplateId = request.TemplateId,
            BaseVersionId = request.BaseVersionId,
            ChangeWeight = request.BaseVersionId is null ? null : request.ChangeWeight ?? MinimalChange.DefaultWeight,   // SC-013, D-59
            TimeLimitSeconds = request.TimeLimitSeconds ?? Math.Min(d.TimeLimitSeconds, SolverDefaults.MaxTimeLimitSeconds),
            Workers = request.Workers ?? d.Workers, Seed = request.Seed ?? d.Seed,
            Status = RunStatus.Queued, CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Runs.Add(run);
        await db.SaveChangesAsync(ct);
        var dto = await Dtos(db.Runs.AsNoTracking().Where(r => r.Id == run.Id)).SingleAsync(ct);
        queue.Enqueue(run.Id);   // after reading the DTO, so the response always shows Queued
        return AcceptedAtAction(nameof(Get), new { id = run.Id }, dto);
    }

    /// <summary>
    /// Cancels a run (FR-060). A queued run is cancelled at once; a running one is signalled (CP-SAT StopSearch, the GA
    /// at its next generation) and keeps its best-so-far timetable as a version. 409 when the run has already finished.
    /// </summary>
    [HttpPost("{id:guid}/cancel")]
    [ProducesResponseType<RunDto>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<RunDto>> Cancel(Guid id, CancellationToken ct)
    {
        var status = await db.Runs.Where(r => r.Id == id).Select(r => (RunStatus?)r.Status).SingleOrDefaultAsync(ct);
        if (status is null) return NotFound();
        if (status is RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled)
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "The run has already finished.",
                detail: $"Run {id} is {status}; only queued or running runs can be cancelled.");

        // Signal first, then switch a still-queued run; the worker claims runs only while they are Queued.
        queue.TryCancelActive(id);
        var now = DateTimeOffset.UtcNow;
        await db.Runs.Where(r => r.Id == id && r.Status == RunStatus.Queued).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Status, RunStatus.Cancelled)
            .SetProperty(r => r.FinishedAt, now), ct);
        return Accepted(await Dtos(db.Runs.AsNoTracking().Where(r => r.Id == id)).SingleAsync(ct));
    }
}
