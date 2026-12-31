using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Import.Upload;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver.Evaluation;
using Timetabling.Solver.Model;

namespace Timetabling.Infrastructure.Quality;

/// <summary>What a data-quality item is about.</summary>
public enum QualityEntity { Section = 1, Instructor = 2, Hall = 3, Course = 4, Term = 5 }

/// <summary>
/// One finding (FR-023, RPT-012). <c>RuleId</c> is the rule or decision of the spec behind it, null where none exists.
/// Error = no run can solve it as it is, or a hard rule is already broken; Warning = something is probably missing or wrong; Info = to know.
/// </summary>
public sealed record QualityItem(string Code, IssueSeverity Severity, string Message, string? RuleId, QualityEntity Entity, int? EntityId, string? EntityName);

/// <summary>A timetable version whose locks are checked; the caller decides which versions the reader may see (D-51).</summary>
public sealed record CheckedVersion(Guid Id, string Name, VersionOrigin Origin);

/// <summary>
/// The data-quality check of a term (FR-023, RPT-012, D-69, D-83). It only reports: it changes nothing and blocks no run.
/// It has no rules of its own. What a section may use comes from the snapshot, the domains and the rules that CP-SAT, the GA and
/// the evaluator use (NFR-006), so it can't say something else than a run does.
/// </summary>
public sealed class DataQualityCheck(TimetablingDbContext db)
{
    private static readonly Timetable Empty = new([]);

    public async Task<List<QualityItem>> CheckAsync(Term term, IReadOnlyList<CheckedVersion> versions, CancellationToken ct = default)
    {
        var builder = new ProblemInstanceBuilder(db);
        var inst = await builder.BuildAsync(term.Id, ct: ct);
        var items = new List<QualityItem>();

        if (inst.Sections.Count == 0)
            items.Add(new("NO_SECTIONS", IssueSeverity.Error, $"{term.Name} has no sections to schedule.", "FR-012", QualityEntity.Term, term.Id, term.Name));
        Sections(inst, items);
        var anyEligible = await db.Eligibilities.AnyAsync(e => e.TermId == term.Id || e.TermId == null, ct);
        await CoursesAsync(inst, term, anyEligible, items, ct);
        await InstructorsAsync(inst, term, anyEligible, items, ct);
        await PlaceholderNamesAsync(items, ct);
        foreach (var v in versions) await LocksAsync(builder, inst, v, items, ct);
        await UnassignedInDraftAsync(inst, term, versions, items, ct);

        return items.OrderBy(i => i.Severity).ThenBy(i => i.Code, StringComparer.Ordinal).ThenBy(i => i.EntityName, StringComparer.Ordinal)
            .ThenBy(i => i.Message, StringComparer.Ordinal).ToList();
    }

    /// <summary>Sections that no run can place: no time or hall is left in the domain the solvers use, or the size is over the limit.</summary>
    private static void Sections(ProblemInstance inst, List<QualityItem> items)
    {
        foreach (var d in Domains.Build(inst, applyLocks: false))
        {
            var name = $"{d.Course.Label} {d.Section.Number}";
            void Add(string code, string message, string rule) =>
                items.Add(new(code, IssueSeverity.Error, message, rule, QualityEntity.Section, d.Section.Id, name));

            if (d.Times.Count == 0)
            {
                var agreed = d.Section.AgreedTime is { } t ? Domains.CheckTime(inst, d.Section, d.Course, t).FirstOrDefault() : null;
                Add("NO_POSSIBLE_TIME", agreed is null ? $"{name} has no possible time in this term." : $"{name}: the agreed time can't be used. {agreed.Message}", agreed?.RuleId ?? "HC-012");
            }
            if (d.Halls.Count == 0)
            {
                if (d.Course.IsPlaceholder)
                    Add("NO_POSSIBLE_HALL", $"{name}: the hall assigned to it is deactivated or has fewer than {d.Section.Size} seats.", "HC-029");
                else
                {
                    // Why each hall is out; the rule that excludes most halls is named first.
                    var why = inst.Halls.SelectMany(h => Domains.CheckHall(inst, d.Section, d.Course, h.Id)).GroupBy(p => p.RuleId)
                        .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).ToList();
                    Add("NO_POSSIBLE_HALL", why.Count == 0 ? $"{name}: there is no active hall."
                        : $"{name} ({d.Section.Size} students) fits none of the {inst.Halls.Count} active halls ({string.Join(", ", why)}).", why.FirstOrDefault() ?? "HC-028");
                }
            }
        }
        foreach (var v in new SectionLimit().Check(new EvaluationContext(inst, Empty)))
            items.Add(SectionItem(inst, "SECTION_TOO_LARGE", v, v.Message + "."));
    }

    private async Task CoursesAsync(ProblemInstance inst, Term term, bool anyEligible, List<QualityItem> items, CancellationToken ct)
    {
        void Add(string code, IssueSeverity severity, int id, string label, string message, string rule) =>
            items.Add(new(code, severity, message, rule, QualityEntity.Course, id, label));

        var own = inst.Courses.Where(c => !c.IsPlaceholder).ToList();
        if (own.Count > 0 && !anyEligible)
            // As on the Offering screen: naming every course would say nothing (D-61).
            items.Add(new("NO_ELIGIBILITY", IssueSeverity.Warning, $"No instructor has eligible courses in {term.Name}, so every section would stay without an instructor.",
                "HC-009", QualityEntity.Term, term.Id, term.Name));
        else
            foreach (var d in Domains.Build(inst, applyLocks: false).Where(d => !d.Course.IsPlaceholder && !d.Instructors.Any(i => i is not null)).DistinctBy(d => d.Course.Id))
                Add("NO_ELIGIBLE_INSTRUCTOR", IssueSeverity.Warning, d.Course.Id, d.Course.Label, $"No available instructor may teach {d.Course.Label}; its sections would stay without an instructor.", "HC-009");

        var offered = own.Select(c => c.Id).ToHashSet();
        var groups = await db.CourseGroups.AsNoTracking().Include(g => g.Codes).Where(g => !g.IsPlaceholder).ToListAsync(ct);
        foreach (var g in groups.Where(g => offered.Contains(g.Id) && g.Codes.Count == 0))
            Add("COURSE_WITHOUT_CODE", IssueSeverity.Warning, g.Id, g.Label, $"{g.Label} has no course code.", "D-13");
        // D-13: codes with the same title are one course. The two groups that share a code on purpose (D-14) have different titles.
        foreach (var same in groups.GroupBy(g => Normal(g.Title)).Where(s => s.Key.Length > 0 && s.Count() > 1 && s.Any(g => offered.Contains(g.Id))))
        {
            var labels = string.Join(", ", same.Select(g => g.Label).Order(StringComparer.Ordinal));
            var first = same.OrderBy(g => g.Label, StringComparer.Ordinal).First(g => offered.Contains(g.Id));
            Add("DUPLICATE_COURSE", IssueSeverity.Warning, first.Id, first.Label, $"The courses {labels} have the same title '{first.Title}'; codes with one title should be one course.", "D-13");
        }
    }

    private async Task InstructorsAsync(ProblemInstance inst, Term term, bool anyEligible, List<QualityItem> items, CancellationToken ct)
    {
        void Add(string code, IssueSeverity severity, int id, string name, string message, string rule) =>
            items.Add(new(code, severity, message, rule, QualityEntity.Instructor, id, name));

        var terms = await db.Terms.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var carried = await db.InstructorPreferences.Where(p => p.TermId == term.Id && p.CarriedFromTermId != null)
            .ToDictionaryAsync(p => p.InstructorId, p => p.CarriedFromTermId!.Value, ct);
        var waiting = (await db.InstructorUnavailabilities.Where(u => u.TermId == term.Id && !u.Approved && !u.Rejected).Select(u => u.InstructorId).ToListAsync(ct)).ToLookup(i => i);
        var offered = inst.Courses.Where(c => !c.IsPlaceholder).Select(c => c.Id).ToHashSet();
        var patterns = inst.Patterns.Where(p => p is { Allowed: true, IsBootcamp: false }).ToList();

        foreach (var i in inst.Instructors)
        {
            // Missing and old answers (FR-023 "missing", "stale"; D-29, D-55). Without answers SC-001 to SC-003 don't count for this person.
            if (i.Preference is null) Add("NO_FORM_ANSWERS", IssueSeverity.Info, i.Id, i.Name, $"{i.Name} has no form answers for {term.Name}.", "D-29");
            else if (carried.TryGetValue(i.Id, out var from))
                Add("OLD_FORM_ANSWERS", IssueSeverity.Info, i.Id, i.Name, $"The answers of {i.Name} are provisional; they come from {terms[from]}.", "D-55");
            if (waiting[i.Id].Any())
                Add("UNAVAILABLE_NOT_APPROVED", IssueSeverity.Warning, i.Id, i.Name, $"{i.Name} has {waiting[i.Id].Count()} unavailable time(s) waiting for approval; they don't count until then.", "D-25");

            // Contradictions.
            if (i.MinSections > i.MaxSections)
                Add("MINIMUM_ABOVE_MAXIMUM", IssueSeverity.Warning, i.Id, i.Name, $"{i.Name}: the minimum load ({i.MinSections}) is above the maximum ({i.MaxSections}).", "HC-010");
            if (anyEligible && offered.Count > 0 && !i.EligibleCourseIds.Overlaps(offered))
                Add("NO_OFFERED_COURSE", IssueSeverity.Warning, i.Id, i.Name, i.EligibleCourseIds.Count == 0 ? $"{i.Name} has no eligible course in {term.Name}."
                    : $"None of the courses {i.Name} may teach is offered in {term.Name}.", "HC-009");
            if (i.Unavailable.Count > 0 && patterns.Count > 0
                && !patterns.Any(p => Enumerable.Range(1, inst.SlotCount).Any(k => p.Cells(k, 1, null).All(c => !i.Unavailable.Contains(c)))))
                Add("NEVER_AVAILABLE", IssueSeverity.Warning, i.Id, i.Name, $"The unavailable times of {i.Name} leave no day pattern and time slot free.", "HC-006");
        }

        // D-55: ticked in the new form, but removed by the administrator before.
        foreach (var r in await (from r in db.RemovedImportItems
                                 where r.Kind == RemovedItemKind.EligibleCourse && r.TermId == term.Id && r.TickedInForm
                                 join i in db.Instructors on r.InstructorId equals i.Id
                                 join g in db.CourseGroups on r.CourseGroupId equals g.Id
                                 select new { i.Id, i.Name, g.Label }).ToListAsync(ct))
            Add("TICKED_BUT_REMOVED", IssueSeverity.Info, r.Id, r.Name, $"{r.Name} ticked {r.Label}, which the administrator removed; it was not added.", "D-55");

        // DATA-020: names and aliases must point to one person, or an import can't match them.
        var people = await db.Instructors.AsNoTracking().Include(i => i.Aliases).Where(i => i.IsActive).ToListAsync(ct);
        foreach (var same in people.SelectMany(p => p.Aliases.Select(a => a.Alias).Append(p.Name).Select(n => (Name: Normal(n), Person: p)))
                     .GroupBy(x => x.Name).Select(g => (g.Key, People: g.Select(x => x.Person).DistinctBy(p => p.Id).OrderBy(p => p.Name, StringComparer.Ordinal).ToList()))
                     .Where(x => x.People.Count > 1))
            Add("DUPLICATE_INSTRUCTOR", IssueSeverity.Warning, same.People[0].Id, same.People[0].Name,
                $"{string.Join(" and ", same.People.Select(p => p.Name))} share the name or alias '{same.Key}'.", "DATA-020");
    }

    /// <summary>X1…X4 are placeholders of the workbooks for a person or hall not known yet (FR-023, FR-058), not records.</summary>
    private async Task PlaceholderNamesAsync(List<QualityItem> items, CancellationToken ct)
    {
        foreach (var i in (await db.Instructors.AsNoTracking().Where(i => i.IsActive && i.Name.ToUpper().StartsWith("X")).ToListAsync(ct)).Where(i => IsPlaceholderName(i.Name)))
            items.Add(new("PLACEHOLDER_NAME", IssueSeverity.Warning, $"'{i.Name}' is a placeholder, not an instructor.", "FR-058", QualityEntity.Instructor, i.Id, i.Name));
        foreach (var h in (await db.Halls.AsNoTracking().Where(h => h.IsActive && h.Code.ToUpper().StartsWith("X")).ToListAsync(ct)).Where(h => IsPlaceholderName(h.Code)))
            items.Add(new("PLACEHOLDER_NAME", IssueSeverity.Warning, $"'{h.Code}' is a placeholder, not a hall.", "D-18", QualityEntity.Hall, h.Id, h.Code));
    }

    /// <summary>
    /// Locks that no run can keep (HC-014): each lock is checked with the evaluator's own rules, using only the locked parts, so
    /// something that is still free is never blamed.
    /// </summary>
    private static async Task LocksAsync(ProblemInstanceBuilder builder, ProblemInstance inst, CheckedVersion version, List<QualityItem> items, CancellationToken ct)
    {
        var locks = await builder.LoadLocksAsync(version.Id, ct);
        if (locks.Count == 0) return;
        var courses = inst.Courses.ToDictionary(c => c.Id);
        var sections = inst.Sections.ToDictionary(s => s.Id);
        // A placeholder's hall and instructor are set in its own data, and an online section uses no hall (HC-029, D-68).
        bool Has(SectionLock l, bool time, bool hall, bool instructor)
        {
            if (!sections.TryGetValue(l.SectionId, out var s)) return false;
            var c = courses[s.CourseId];
            return (!time || l.Time) && (!hall || l.Hall && !c.IsPlaceholder && !c.IsOnline) && (!instructor || l.Instructor && !c.IsPlaceholder);
        }

        void Check(bool time, bool hall, bool instructor, params IRule[] rules)
        {
            var locked = locks.Values.Where(l => Has(l, time, hall, instructor)).OrderBy(l => l.SectionId)
                .Select(l => new Placement(l.SectionId, l.PatternId, l.StartSlot, l.HallId, l.InstructorId, l.SessionSlot)).ToList();
            if (locked.Count == 0) return;
            foreach (var v in new Evaluator(rules).Evaluate(inst, new Timetable(locked)).HardViolations)
            {
                var message = $"Locks in '{version.Name}': {v.Message}.";
                items.Add(v.RuleId == "HC-010" && inst.Instructors.FirstOrDefault(i => i.Id == v.InstructorId) is { } who
                    ? new("LOCK_CONFLICT", IssueSeverity.Error, message, v.RuleId, QualityEntity.Instructor, who.Id, who.Name)
                    : SectionItem(inst, "LOCK_CONFLICT", v, message));
            }
        }

        Check(time: true, hall: false, instructor: false, new AllowedPatternAndSlots(), new BootcampPattern());
        Check(time: false, hall: true, instructor: false, new HallCapacity(), new FixedHalls(), new ComputerHalls(), new HallNeeded());
        Check(time: false, hall: false, instructor: true, new Solver.Evaluation.Eligibility(), new RankLimits());
        Check(time: true, hall: true, instructor: false, new HallClash());
        Check(time: true, hall: false, instructor: true, new InstructorClash(), new Unavailability());
    }

    /// <summary>FR-023, FR-058: how many sections of the imported draft had no instructor, or a placeholder such as X3, in the workbook.</summary>
    private async Task UnassignedInDraftAsync(ProblemInstance inst, Term term, IReadOnlyList<CheckedVersion> versions, List<QualityItem> items, CancellationToken ct)
    {
        var own = inst.Courses.Where(c => !c.IsPlaceholder).Select(c => c.Id).ToHashSet();
        var sections = inst.Sections.Where(s => own.Contains(s.CourseId)).Select(s => s.Id).ToHashSet();
        foreach (var v in versions.Where(v => v.Origin == VersionOrigin.Import))
        {
            var open = (await db.Assignments.Where(a => a.VersionId == v.Id && a.InstructorId == null).Select(a => a.SectionId).ToListAsync(ct)).Count(sections.Contains);
            if (open > 0)
                items.Add(new("IMPORTED_WITHOUT_INSTRUCTOR", IssueSeverity.Info, $"'{v.Name}' has {open} section(s) without an instructor (empty, or a placeholder such as X3).",
                    "FR-058", QualityEntity.Term, term.Id, term.Name));
        }
    }

    private static QualityItem SectionItem(ProblemInstance inst, string code, Violation v, string message)
    {
        var s = v.SectionIds.Count > 0 ? inst.Sections.FirstOrDefault(s => s.Id == v.SectionIds[0]) : null;
        var label = s is null ? null : $"{inst.Courses.First(c => c.Id == s.CourseId).Label} {s.Number}";
        return new(code, IssueSeverity.Error, message, v.RuleId, QualityEntity.Section, s?.Id, label);
    }

    private static bool IsPlaceholderName(string n) => n.Length >= 2 && n[0] is 'X' or 'x' && n.Skip(1).All(char.IsAsciiDigit);

    private static string Normal(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
}
