using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using Timetabling.Api.Controllers.Management;
using Timetabling.Domain;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Api.Controllers;

/// <summary>Checks and locks shared by the instructor's form and the administrator's screens (FR-048, HC-006, D-25).</summary>
internal static class PreferenceFormChecks
{
    /// <summary>The times as a set; an entry that is not one teaching day and one existing slot becomes a model error.</summary>
    public static HashSet<(TeachingDays Day, int Slot)> Times(
        IEnumerable<UnavailableTimesController.UnavailableTimeDto?> times, int slots, string field, ModelStateDictionary state)
    {
        var wanted = new HashSet<(TeachingDays, int)>();
        foreach (var t in times)
        {
            if (t is not { Day: { } day, Slot: { } slot })
            {
                state.AddModelError(field, "Every time needs a day and a slot.");
                continue;
            }
            if (day == TeachingDays.None || !Enum.IsDefined(day))   // one day per entry, not a combination
                state.AddModelError(field, $"'{day}' is not one teaching day (Sat to Thu).");
            if (slot < 1 || slot > slots) state.AddModelError(field, $"Slot {slot} does not exist; use 1 to {slots}.");
            wanted.Add((day, slot));
        }
        return wanted;
    }

    /// <summary>
    /// One change of an instructor's answers and unavailable times at a time, held until the transaction ends, so two
    /// requests at once can't store a time twice or approve a time that is being withdrawn.
    /// </summary>
    public static Task LockInstructorAnswersAsync(this TimetablingDbContext db, int instructorId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM instructors WHERE id = {instructorId} FOR NO KEY UPDATE", ct);

    /// <summary>
    /// Keeps the term's deadline from changing while a form is being saved. Taken before the instructor's lock, always in
    /// that order.
    /// </summary>
    public static Task LockDeadlineAsync(this TimetablingDbContext db, int termId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM terms WHERE id = {termId} FOR SHARE", ct);
}
