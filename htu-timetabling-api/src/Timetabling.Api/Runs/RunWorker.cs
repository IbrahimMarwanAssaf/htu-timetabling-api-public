using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Timetabling.Domain;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver;

namespace Timetabling.Api.Runs;

/// <summary>
/// Background worker for optimisation runs (FR-060, D-36): reads run IDs from <see cref="RunQueue"/> and executes them
/// one at a time. Builds the snapshot (NFR-006) with the locks of the run's base version (HC-014, FR-034; default the
/// term's imported version), hints with that version, calls CP-SAT or the GA,
/// counts changes when the run re-optimises from a version (SC-013, D-59), saves progress every ~2 s, and saves the best timetable as a new version with the run's wall time (NFR-002, A6).
/// A cancelled run keeps its best-so-far timetable as a version when there is one.
/// </summary>
public sealed class RunWorker(
    RunQueue queue,
    IDbContextFactory<TimetablingDbContext> dbFactory,
    ISchedulerFactory schedulers,
    IOptions<SolverDefaults> defaults,
    ILogger<RunWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RecoverAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Keep serving the read endpoints, e.g. when the database lacks the runs migration.
            log.LogError(ex, "Could not recover runs at startup; is the database migrated?");
        }
        await foreach (var runId in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await ExecuteRunAsync(runId, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Run {RunId} failed outside the solver", runId);
            }
        }
    }

    /// <summary>
    /// A run left Running belongs to a process that stopped: it becomes Failed. Queued runs are put on the queue again,
    /// oldest first.
    /// </summary>
    private async Task RecoverAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var failed = await db.Runs.Where(r => r.Status == RunStatus.Running).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Status, RunStatus.Failed)
            .SetProperty(r => r.FinishedAt, now)
            .SetProperty(r => r.ErrorMessage, "The server stopped while the run was in progress."), ct);
        if (failed > 0) log.LogWarning("Marked {Count} interrupted runs as Failed", failed);
        foreach (var id in await db.Runs.Where(r => r.Status == RunStatus.Queued).OrderBy(r => r.CreatedAt).Select(r => r.Id).ToListAsync(ct))
            queue.Enqueue(id);
    }

    private async Task ExecuteRunAsync(Guid runId, CancellationToken stoppingToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        // Register before the Queued → Running switch, so a cancel request in between always reaches this run.
        queue.SetActive(runId, cts);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(stoppingToken);
            var started = DateTimeOffset.UtcNow;
            var claimed = await db.Runs.Where(r => r.Id == runId && r.Status == RunStatus.Queued).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, RunStatus.Running)
                .SetProperty(r => r.StartedAt, started), stoppingToken);
            if (claimed == 0) return;   // cancelled while queued, or already handled

            var run = await db.Runs.AsNoTracking().SingleAsync(r => r.Id == runId, stoppingToken);
            log.LogInformation("Run {RunId} started: {Engine}, term {TermId}, {Seconds} s", runId, run.Engine, run.TermId, run.TimeLimitSeconds);

            SolveResult? result = null;
            Solver.Model.ProblemInstance? instance = null;
            string? error = null;
            var progress = new LatestProgress();
            try
            {
                var builder = new ProblemInstanceBuilder(db);
                var baseId = run.BaseVersionId ?? await db.TimetableVersions
                    .Where(v => v.TermId == run.TermId && v.Origin == VersionOrigin.Import)
                    .OrderBy(v => v.CreatedAt).Select(v => (Guid?)v.Id).FirstOrDefaultAsync(cts.Token);
                instance = await builder.BuildAsync(run.TermId, run.TemplateId, baseId, cts.Token);   // HC-014 locks
                var hint = baseId is { } h ? await builder.LoadStartAsync(h, cts.Token) : null;
                // SC-013 (D-59): only a run that re-optimises from a chosen version counts changes.
                if (run.ChangeWeight is { } changeWeight)
                {
                    if (run.BaseVersionId is null) throw new InvalidOperationException("The starting version was deleted before the run started.");
                    instance = instance.ReoptimisedFrom(hint!, changeWeight);
                }
                // FR-046, NFR-010: saved before solving, so a failed or cancelled run has it too.
                var (rules, fingerprint) = (RunInputs.Rules(instance), RunInputs.DataFingerprint(instance, hint));
                await db.Runs.Where(r => r.Id == runId).ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Rules, rules)
                    .SetProperty(r => r.DataFingerprint, fingerprint), cts.Token);
                var options = new SolveOptions(run.TimeLimitSeconds, run.Workers, run.Seed) { Hint = hint };

                var solve = schedulers.Create(run.Engine).SolveAsync(instance, options, progress, cts.Token);
                var interval = TimeSpan.FromSeconds(Math.Max(0.2, defaults.Value.ProgressIntervalSeconds));
                while (await Task.WhenAny(solve, Task.Delay(interval, CancellationToken.None)) != solve)
                    await SaveProgressAsync(runId, progress.Latest);
                result = await solve;
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                // cancelled before the solver produced anything
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Run {RunId} failed", runId);
                error = PublicMessage(ex);
            }

            if (result is { Status: SolveStatus.Infeasible } && instance is { Locks.Count: > 0 } && error is null)
                error = "No timetable: a locked value is outside its section's allowed values, or the locks conflict (HC-014).";
            if (result is { Status: SolveStatus.Infeasible } && instance is { } i && i.Courses.Any(c => c.IsPlaceholder))
                error = $"{error ?? "No timetable."} Check the agreed times, halls and sizes of the placeholders too (HC-029).";
            await FinishAsync(run, result, progress.Latest, cts.IsCancellationRequested, stoppingToken.IsCancellationRequested, error,
                instance?.Locks);
        }
        finally
        {
            queue.ClearActive(runId);
        }
    }

    /// <summary>
    /// The text stored in the run and shown on the screen (NFR-011). A database error can name the server, the database
    /// user or an SQL object, so it stays in the server log (NFR-016).
    /// </summary>
    public static string PublicMessage(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is System.Data.Common.DbException or DbUpdateException)
                return "The database refused or lost the connection during the run. The server log has the details.";
        return ex.Message;
    }

    private async Task SaveProgressAsync(Guid runId, SolveProgress? p)
    {
        if (p is null) return;
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Runs.Where(r => r.Id == runId && r.Status == RunStatus.Running).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Objective, p.Objective)
            .SetProperty(r => r.Bound, p.Bound)
            .SetProperty(r => r.ElapsedSeconds, p.ElapsedSeconds)
            .SetProperty(r => r.EtaSeconds, p.EtaSeconds)
            .SetProperty(r => r.SolutionsFound, p.SolutionsFound));
    }

    /// <summary>Final state. Saves are not cancellable, so a stopping server still records the outcome.</summary>
    private async Task FinishAsync(Domain.Entities.Run snapshot, SolveResult? result, SolveProgress? last, bool cancelled, bool shuttingDown, string? error,
        IReadOnlyDictionary<int, Solver.Model.SectionLock>? locks)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var run = await db.Runs.SingleAsync(r => r.Id == snapshot.Id);
        run.FinishedAt = DateTimeOffset.UtcNow;
        run.EtaSeconds = 0;
        if (last is not null) { run.SolutionsFound = last.SolutionsFound; run.Bound = last.Bound; }

        if (result is not null)
        {
            run.SolverStatus = result.Status.ToString();
            run.EngineDetail = result.Engine;
            run.WallSeconds = result.WallSeconds;        // NFR-002, A6
            run.ElapsedSeconds = result.WallSeconds;
            if (result.Timetable is not null)
            {
                run.FirstFeasibleSeconds = result.FirstFeasibleSeconds;   // RPT-009, from the solver itself
                run.Objective = result.Objective;
                if (result.Bound != 0 || run.Bound is null) run.Bound = result.Bound;
                var template = run.TemplateId is { } t ? await db.ConstraintTemplates.Where(x => x.Id == t).Select(x => x.Name).SingleOrDefaultAsync() : null;
                var name = $"{VersionWriter.EngineName(run.Engine)} {JordanTime.Text(DateTimeOffset.UtcNow)} ({run.TimeLimitSeconds} s, seed {run.Seed}, " +
                           $"{template ?? "default template"}{(run.BaseVersionId is null ? "" : $", from base version, change weight {run.ChangeWeight ?? 0}")}, {result.Status}{(cancelled ? ", cancelled" : "")})";
                VersionWriter.Add(db, run.TermId, run.Engine, name, result.Timetable, run.Id, locks);
            }
        }
        else if (run.StartedAt is { } s)
        {
            run.ElapsedSeconds = (run.FinishedAt.Value - s).TotalSeconds;
        }

        if (error is not null) { run.Status = RunStatus.Failed; run.ErrorMessage = error; }
        else if (cancelled)
        {
            run.Status = RunStatus.Cancelled;
            if (shuttingDown) run.ErrorMessage = "The server stopped during the run.";
        }
        else if (result?.Timetable is null)
        {
            run.Status = RunStatus.Failed;
            run.ErrorMessage = $"No timetable found ({result?.Status.ToString() ?? "no result"}).";
        }
        else run.Status = RunStatus.Completed;

        await db.SaveChangesAsync();
        log.LogInformation("Run {RunId} finished: {Status}, solver {SolverStatus}, {Wall:F1} s", run.Id, run.Status, run.SolverStatus, run.WallSeconds);
    }

    /// <summary>Keeps the newest progress report; the worker saves it on its own schedule (FR-060).</summary>
    private sealed class LatestProgress : IProgress<SolveProgress>
    {
        private SolveProgress? _latest;
        public SolveProgress? Latest => Volatile.Read(ref _latest);
        public void Report(SolveProgress value) => Volatile.Write(ref _latest, value);
    }
}
