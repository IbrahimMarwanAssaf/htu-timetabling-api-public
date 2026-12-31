using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;

namespace Timetabling.Infrastructure.Data;

/// <summary>The stored section limits (D-20, HC-011, FR-018).</summary>
public static class StoredLimits
{
    /// <summary>The section limit a course of this Pearson level gets now.</summary>
    public static async Task<int> SectionLimitForAsync(this TimetablingDbContext db, PearsonLevel level, CancellationToken ct = default) =>
        (await db.SectionLimits.AsNoTracking().SingleAsync(ct)).For(level);
}
