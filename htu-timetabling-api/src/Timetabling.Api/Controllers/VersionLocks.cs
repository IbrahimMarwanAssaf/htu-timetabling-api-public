using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Api.Controllers;

/// <summary>
/// Row locks that keep a version's status and its content in step when two people act at once (D-50, D-51). They are
/// database locks, held until the transaction ends; the caller reads the version after taking the lock, so it sees what
/// the other person saved.
/// </summary>
internal static class VersionLocks
{
    /// <summary>
    /// Starts an edit of a version's assignments. Edits share the lock, but a status change waits for them and they wait
    /// for it, so a version that was submitted meanwhile is refused instead of changed (D-50).
    /// </summary>
    public static async Task<IDbContextTransaction> BeginEditAsync(this TimetablingDbContext db, Guid versionId, CancellationToken ct)
    {
        var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM timetable_versions WHERE id = {versionId} FOR SHARE", ct);
        return tx;
    }

    /// <summary>One status change of a version at a time.</summary>
    public static Task LockForStatusChangeAsync(this TimetablingDbContext db, Guid versionId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM timetable_versions WHERE id = {versionId} FOR NO KEY UPDATE", ct);

    /// <summary>One publication per term at a time. Taken before the version's lock, always in that order.</summary>
    public static Task LockTermForPublishAsync(this TimetablingDbContext db, int termId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM terms WHERE id = {termId} FOR NO KEY UPDATE", ct);
}
