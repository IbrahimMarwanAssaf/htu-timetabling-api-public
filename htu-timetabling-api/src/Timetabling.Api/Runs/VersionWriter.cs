using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Solver.Model;

namespace Timetabling.Api.Runs;

/// <summary>
/// Saves a solver timetable as a new Draft version (FR-044, D-30), linked to the run that made it (NFR-002). The base
/// version's lock flags are carried over (HC-014), so a further re-optimisation keeps the same values fixed.
/// </summary>
public static class VersionWriter
{
    public static VersionOrigin OriginOf(RunEngine engine) => engine == RunEngine.Genetic ? VersionOrigin.Genetic : VersionOrigin.CpSat;

    public static string EngineName(RunEngine engine) => engine == RunEngine.Genetic ? "GA" : "CP-SAT";

    public static TimetableVersion Add(TimetablingDbContext db, int termId, RunEngine engine, string name, Timetable timetable, Guid runId,
        IReadOnlyDictionary<int, SectionLock>? locks = null)
    {
        SectionLock? L(int sectionId) => locks is not null && locks.TryGetValue(sectionId, out var l) ? l : null;
        var version = new TimetableVersion
        {
            Id = Guid.NewGuid(), TermId = termId, Status = VersionStatus.Draft, CreatedAt = DateTimeOffset.UtcNow,
            Origin = OriginOf(engine), Name = name, RunId = runId,
            Assignments = timetable.Placements.Select(p => new Assignment
            {
                SectionId = p.SectionId, DayPatternId = p.PatternId, StartSlot = p.StartSlot, SessionSlot = p.SessionSlot, HallId = p.HallId, InstructorId = p.InstructorId,
                LockTime = L(p.SectionId)?.Time ?? false, LockHall = L(p.SectionId)?.Hall ?? false,
                LockInstructor = L(p.SectionId)?.Instructor ?? false,
            }).ToList(),
        };
        db.TimetableVersions.Add(version);
        return version;
    }
}
