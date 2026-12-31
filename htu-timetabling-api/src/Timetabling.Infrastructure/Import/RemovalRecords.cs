using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Infrastructure.Import;

/// <summary>
/// Records of what the administrator removed on the screens (D-52). The management endpoints call
/// <see cref="Removed"/> and <see cref="Added"/>; the importer asks <see cref="LoadAsync"/> which items to skip.
/// For an instructor's course both also store the choice with its time, which decides what new terms start with (D-61).
/// Changes are added to the context and saved with the caller's SaveChanges.
/// </summary>
public static class RemovalRecords
{
    /// <summary>Issue kind for an item re-import did not add back because the administrator removed it (D-52).</summary>
    public const string SkippedKind = "Skipped: removed by administrator";

    /// <summary>Issue kind: the new form ticks a course the administrator removed in an earlier term (D-55).</summary>
    public const string TickedAgainKind = "Ticked again: removed by administrator";

    /// <summary>How <see cref="RemovedImportItem.Code"/> names a place in a study plan, e.g. "2022-CS Y4-S1" (D-83).</summary>
    public static string PlanKey(PlanVersion plan, StudyProgram program, string semester) => $"{(int)plan}-{program} {semester}";

    public static async Task RemovedAsync(TimetablingDbContext db, RemovedItemKind kind, int courseGroupId, string? code = null,
        int? hallId = null, int? instructorId = null, int? termId = null, string? by = null, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        if (kind == RemovedItemKind.EligibleCourse) AddChoice(db, courseGroupId, instructorId, termId, allowed: false, by, now);
        if (await Matching(db, kind, courseGroupId, code, hallId, instructorId, termId).AnyAsync(ct)) return;
        db.RemovedImportItems.Add(new RemovedImportItem
        {
            Kind = kind, CourseGroupId = courseGroupId, Code = code, HallId = hallId, InstructorId = instructorId, TermId = termId,
            RemovedBy = by, RemovedAt = now,
        });
    }

    public static async Task AddedAsync(TimetablingDbContext db, RemovedItemKind kind, int courseGroupId, string? code = null,
        int? hallId = null, int? instructorId = null, int? termId = null, string? by = null, CancellationToken ct = default)
    {
        if (kind == RemovedItemKind.EligibleCourse) AddChoice(db, courseGroupId, instructorId, termId, allowed: true, by, DateTimeOffset.UtcNow);
        db.RemovedImportItems.RemoveRange(await Matching(db, kind, courseGroupId, code, hallId, instructorId, termId).ToListAsync(ct));
    }

    private static void AddChoice(TimetablingDbContext db, int courseGroupId, int? instructorId, int? termId, bool allowed, string? by, DateTimeOffset at) =>
        db.EligibilityChoices.Add(new EligibilityChoice
        {
            InstructorId = instructorId!.Value, CourseGroupId = courseGroupId, TermId = termId!.Value, Allowed = allowed, MadeBy = by, MadeAt = at,
        });

    private static IQueryable<RemovedImportItem> Matching(TimetablingDbContext db, RemovedItemKind kind, int courseGroupId,
        string? code, int? hallId, int? instructorId, int? termId) =>
        db.RemovedImportItems.Where(r => r.Kind == kind && r.CourseGroupId == courseGroupId && r.Code == code
                                         && r.HallId == hallId && r.InstructorId == instructorId && r.TermId == termId);

    public sealed record Index(IReadOnlyList<RemovedImportItem> Items)
    {
        public RemovedImportItem? Code(int groupId, string code) =>
            Items.FirstOrDefault(r => r.Kind == RemovedItemKind.CourseCode && r.CourseGroupId == groupId && r.Code == code);
        public RemovedImportItem? Hall(int groupId, int hallId) =>
            Items.FirstOrDefault(r => r.Kind == RemovedItemKind.FixedHall && r.CourseGroupId == groupId && r.HallId == hallId);
        /// <summary>A course removed from an instructor in a term, whatever its source (D-55).</summary>
        public RemovedImportItem? Eligible(int instructorId, int groupId, int termId) =>
            Items.FirstOrDefault(r => r.Kind == RemovedItemKind.EligibleCourse && r.CourseGroupId == groupId
                                      && r.InstructorId == instructorId && r.TermId == termId);
        /// <summary>A course the administrator took out of a semester of a study plan (D-83).</summary>
        public RemovedImportItem? Plan(int groupId, string planKey) =>
            Items.FirstOrDefault(r => r.Kind == RemovedItemKind.PlanCourse && r.CourseGroupId == groupId && r.Code == planKey);
        /// <summary>A placeholder the administrator no longer offers in a term (FR-056).</summary>
        public RemovedImportItem? Placeholder(int groupId, int termId) =>
            Items.FirstOrDefault(r => r.Kind == RemovedItemKind.PlaceholderOffering && r.CourseGroupId == groupId && r.TermId == termId);
    }

    public static async Task<Index> LoadAsync(TimetablingDbContext db, CancellationToken ct) =>
        new(await db.RemovedImportItems.AsNoTracking().ToListAsync(ct));

    /// <summary>"by admin on 2026-12-14 15:02 (Jordan time)", for the import report.</summary>
    public static string Describe(RemovedImportItem r) =>
        $"removed{(r.RemovedBy is null ? "" : $" by {r.RemovedBy}")} on {JordanTime.Labelled(r.RemovedAt)}";
}
