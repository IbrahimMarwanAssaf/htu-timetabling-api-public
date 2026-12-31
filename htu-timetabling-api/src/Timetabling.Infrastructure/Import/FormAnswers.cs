using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Infrastructure.Import;

/// <summary>
/// The rule of D-55 for a new form, whether it comes from the Google Form file or from the instructor's own form (FR-048): it
/// replaces all of the instructor's answers and ticked courses of the term, carried over or not. Taught-before and
/// admin-allowed courses stay. A ticked course the administrator removed is marked on its removal record, not added.
/// </summary>
public sealed class FormAnswers
{
    private readonly TimetablingDbContext db;
    private readonly Instructor instructor;
    private readonly int termId;
    private readonly Dictionary<int, RemovedImportItem> removed;

    private FormAnswers(TimetablingDbContext db, Instructor instructor, int termId, Dictionary<int, RemovedImportItem> removed) =>
        (this.db, this.instructor, this.termId, this.removed) = (db, instructor, termId, removed);

    /// <summary>
    /// Deletes the old answers and ticks at once, so call it inside a transaction. The caller then ticks the new courses,
    /// adds the new <see cref="InstructorPreference"/> and saves.
    /// </summary>
    public static async Task<FormAnswers> ReplaceAsync(TimetablingDbContext db, Instructor instructor, int termId, CancellationToken ct = default)
    {
        if (instructor.Id == 0) return new(db, instructor, termId, []);   // not saved yet, so there is nothing to replace
        await db.InstructorPreferences.Where(p => p.TermId == termId && p.InstructorId == instructor.Id).ExecuteDeleteAsync(ct);
        await db.Eligibilities.Where(e => e.TermId == termId && e.InstructorId == instructor.Id && e.Source == EligibilitySource.Ticked)
            .ExecuteDeleteAsync(ct);
        var removed = await db.RemovedImportItems
            .Where(r => r.Kind == RemovedItemKind.EligibleCourse && r.TermId == termId && r.InstructorId == instructor.Id)
            .ToDictionaryAsync(r => r.CourseGroupId, ct);
        foreach (var r in removed.Values) r.TickedInForm = false;
        return new(db, instructor, termId, removed);
    }

    /// <summary>
    /// Adds a ticked course (D-23, SC-004). Returns the removal record instead when the administrator removed the course:
    /// it is shown to the administrator and not added (D-52, D-55).
    /// </summary>
    public RemovedImportItem? Tick(int courseGroupId)
    {
        if (removed.TryGetValue(courseGroupId, out var record))
        {
            record.TickedInForm = true;
            return record;
        }
        db.Eligibilities.Add(new Eligibility
        {
            Instructor = instructor, CourseGroupId = courseGroupId, Source = EligibilitySource.Ticked, TermId = termId,
        });
        return null;
    }
}
