namespace Timetabling.Domain.Entities;

/// <summary>
/// One optimisation run (FR-060, D-34, D-36): a background job, one at a time, cancellable, with progress and ETA.
/// The wall time is recorded for every run (NFR-002) and is acceptance measure A6 (§19.1, RPT-011).
/// </summary>
public class Run
{
    public Guid Id { get; set; }
    public int TermId { get; set; }
    public RunEngine Engine { get; set; }
    /// <summary>Constraint template (FR-054); null = the default template.</summary>
    public int? TemplateId { get; set; }
    /// <summary>
    /// Re-optimisation base (FR-034): the version whose locks (HC-014) and hints the run uses; null = the term's
    /// imported version.
    /// </summary>
    public Guid? BaseVersionId { get; set; }
    /// <summary>
    /// SC-013 (D-59): cost of one changed time, hall or instructor against the base version. Set only for a run that
    /// re-optimises from a version; null = changes are not counted (normal runs, and runs made before D-59).
    /// </summary>
    public int? ChangeWeight { get; set; }
    public int TimeLimitSeconds { get; set; }
    public int Workers { get; set; }
    public int Seed { get; set; }

    // What the run was solved with (FR-046, NFR-010), saved when it starts. Null for runs made before this was recorded.
    /// <summary>The rules and weights of this run; its template may have been edited since.</summary>
    public List<RunRule>? Rules { get; set; }
    /// <summary>Equal = the same data, locks and starting timetable. The weights are not part of it.</summary>
    public string? DataFingerprint { get; set; }

    public RunStatus Status { get; set; } = RunStatus.Queued;
    /// <summary>Solver outcome when finished: Optimal, Feasible, Infeasible, NoSolution…</summary>
    public string? SolverStatus { get; set; }
    /// <summary>Engine description reported by the solver, e.g. GA generations.</summary>
    public string? EngineDetail { get; set; }

    // Progress (FR-060), saved every ~2 s while running.
    public long? Objective { get; set; }
    public long? Bound { get; set; }
    public double? ElapsedSeconds { get; set; }
    public double? EtaSeconds { get; set; }
    public int SolutionsFound { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    /// <summary>Solver wall time in seconds, model building included (NFR-002, A6).</summary>
    public double? WallSeconds { get; set; }
    /// <summary>
    /// Time to feasible (RPT-009): seconds from the solver's start to its first timetable without hard violations, on
    /// the same clock as <see cref="WallSeconds"/>. Null when the run found none, and for runs saved before it was recorded.
    /// </summary>
    public double? FirstFeasibleSeconds { get; set; }
    public string? ErrorMessage { get; set; }

    /// <summary>The version saved from this run's best timetable, if any.</summary>
    public TimetableVersion? ResultVersion { get; set; }
}

/// <summary>One rule as a run used it (FR-046). Weight is null for hard rules.</summary>
public sealed record RunRule(string RuleId, bool Enabled, int? Weight);
