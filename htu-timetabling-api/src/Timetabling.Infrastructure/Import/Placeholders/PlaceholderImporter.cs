using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;
using Timetabling.Infrastructure.Solving;
using Timetabling.Solver.Model;

namespace Timetabling.Infrastructure.Import.Placeholders;

/// <summary>The file breaks a rule or names something unknown; nothing was written.</summary>
public sealed class PlaceholderFileException(IReadOnlyList<string> problems) : Exception(string.Join(Environment.NewLine, problems))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>
/// Enters placeholder events of a term from a file (HC-027, HC-029, FR-056, D-09, D-43). Checks the whole file first and
/// then writes it in one transaction. Safe to run again (D-52): it adds only what is missing, keeps and reports every
/// value that differs, and never brings back a placeholder the administrator removed from the term. With
/// <c>replace</c> the values of the file win. It never deletes a course, a section or an SCI course's data.
/// </summary>
public sealed class PlaceholderImporter(TimetablingDbContext db)
{
    public const string SampleLabel = "Sample data";

    public async Task<ImportReport> ImportAsync(Term term, PlaceholderFile file, string fileName, bool replace = false, CancellationToken ct = default)
    {
        var report = new ImportReport();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var patterns = await db.DayPatterns.AsNoTracking().ToListAsync(ct);
        var halls = await db.Halls.AsNoTracking().Include(h => h.Aliases).Where(h => h.IsActive).ToListAsync(ct);
        var slotCount = await db.TimeSlots.CountAsync(ct);
        var groups = await db.CourseGroups.Include(g => g.Codes).AsSplitQuery().ToListAsync(ct);
        var offerings = await db.Offerings.Include(o => o.Sections).ThenInclude(s => s.Placeholder).AsSplitQuery()
            .Where(o => o.TermId == term.Id && o.CourseGroup!.IsPlaceholder).ToDictionaryAsync(o => o.CourseGroupId, ct);

        var problems = Check(term, file, patterns, halls, slotCount);
        foreach (var p in file.Placeholders)
            if (groups.FirstOrDefault(g => Same(g.Label, p.Label)) is { } g)
                problems.AddRange(await CheckExistingAsync(term, p, g, offerings.GetValueOrDefault(g.Id), replace, ct));
        if (problems.Count > 0) throw new PlaceholderFileException(problems);

        var clashGroups = await db.ClashGroups.Include(c => c.Courses).ToDictionaryAsync(c => c.Name, ct);
        var removed = await RemovalRecords.LoadAsync(db, ct);
        var now = DateTimeOffset.UtcNow;
        var limit = await db.SectionLimitForAsync(PearsonLevel.None, ct);

        foreach (var p in file.Placeholders)
        {
            void Issue(string kind, string text) => report.Issue(kind, $"{p.Label}: {text}", fileName);
            // Keeps an existing value and reports the difference, or takes the file's value with replace (D-52).
            void Value<T>(string what, T current, T wanted, Action<T> set)
            {
                if (EqualityComparer<T>.Default.Equals(current, wanted)) return;
                if (replace) { set(wanted); report.Count("Values replaced"); }
                else Issue(ReferenceImporter.DifferenceKind, $"{what} is {Show(current)}, the file says {Show(wanted)}");
            }

            // ---- the course, shared by all terms
            var codes = p.Codes.Select(c => c.Trim()).Distinct().ToList();
            var group = groups.FirstOrDefault(g => Same(g.Label, p.Label));
            var isNew = group is null;
            if (group is null)
            {
                group = new CourseGroup
                {
                    Label = p.Label.Trim(), Title = p.Title.Trim(), IsPlaceholder = true, IsBootcamp = p.Bootcamp, MeetingSlots = p.MeetingSlots,
                    SectionLimit = limit,   // D-20 for a course without Pearson level; not applied to placeholders (HC-011)
                    Codes = codes.Select(c => new CourseCode { Code = c }).ToList(),
                };
                db.CourseGroups.Add(group);
                report.Count("Placeholder courses added");
            }
            else
            {
                Value("title", group.Title, p.Title.Trim(), v => group.Title = v);
                Value("codes", List(group.Codes.Select(c => c.Code)), List(codes), _ =>
                {
                    group.Codes.RemoveAll(c => !codes.Contains(c.Code));
                    foreach (var c in codes.Where(c => group.Codes.All(x => x.Code != c))) group.Codes.Add(new CourseCode { Code = c });
                });
                group.IsBootcamp = p.Bootcamp;       // equal, or checked by CheckExistingAsync
                group.MeetingSlots = p.MeetingSlots;
            }

            // ---- its clash groups (D-15)
            var wanted = p.Groups.Select(g => (Plan: (PlanVersion)g.Plan, g.Program, g.YearLevel)).Distinct()
                .ToDictionary(g => ReferenceImporter.ClashGroupName(g.Plan, g.Program, g.YearLevel));
            void Join(IEnumerable<string> names)
            {
                foreach (var name in names)
                {
                    if (!clashGroups.TryGetValue(name, out var cg))
                    {
                        cg = new ClashGroup { Name = name, Plan = wanted[name].Plan, Program = wanted[name].Program, YearLevel = wanted[name].YearLevel };
                        db.ClashGroups.Add(cg);
                        clashGroups[name] = cg;
                    }
                    cg.Courses.Add(group);
                }
            }
            var member = clashGroups.Values.Where(c => !c.IsManual && c.Courses.Contains(group)).Select(c => c.Name).ToList();
            if (isNew) Join(wanted.Keys);
            else Value("clash groups", List(member), List(wanted.Keys), _ =>
            {
                foreach (var name in member.Where(n => !wanted.ContainsKey(n))) clashGroups[name].Courses.Remove(group);
                Join(wanted.Keys.Except(member));
            });
            foreach (var (name, g) in wanted.OrderBy(w => w.Key))
                if (!ClashGroupSelection.IsActive(clashGroups.TryGetValue(name, out var cg) ? cg : new ClashGroup { Plan = g.Plan, Program = g.Program, YearLevel = g.YearLevel }, term))
                    Issue("Clash group not active in this term (D-44)", $"{name} has no students in {term.Name}, so it blocks nobody there");

            // ---- its sections in this term
            if (!offerings.TryGetValue(group.Id, out var offering) || isNew)
            {
                if (!isNew && removed.Placeholder(group.Id, term.Id) is { } r && !replace)
                {
                    Issue(RemovalRecords.SkippedKind, $"not offered in {term.Name}: {RemovalRecords.Describe(r)}");
                    continue;
                }
                offering = new Offering { TermId = term.Id, CourseGroup = group };
                db.Offerings.Add(offering);
                if (!isNew) await RemovalRecords.AddedAsync(db, RemovedItemKind.PlaceholderOffering, group.Id, termId: term.Id, ct: ct);
                foreach (var s in p.Sections) AddSection(s);
                continue;
            }
            foreach (var s in p.Sections)
            {
                if (offering.Sections.FirstOrDefault(x => x.Number == s.Number) is not { } section)
                {
                    if (replace) AddSection(s);
                    else Issue(ReferenceImporter.DifferenceKind, $"section {s.Number} is in the file, but not in {term.Name}");
                    continue;
                }
                Value($"size of section {s.Number}", section.PlanningSize, s.Size, v => section.PlanningSize = v);
                // An empty time or hall was never agreed or assigned, so filling it overwrites nothing.
                var current = section.Placeholder;
                var (time, hall) = (Time(current), current?.HallId);
                var fromFile = Event(s);
                if (time is null && Time(fromFile) is { } agreed) { SetTime(Target(), agreed); report.Count("Agreed times added"); }
                else Value($"time of section {s.Number}", ShowTime(time), ShowTime(Time(fromFile)), _ => SetTime(Target(), Time(fromFile)));
                if (hall is null && fromFile.HallId is { } assigned) { Target().HallId = assigned; report.Count("Halls assigned"); }
                else Value($"hall of section {s.Number}", HallCode(hall), HallCode(fromFile.HallId), _ => Target().HallId = fromFile.HallId);

                PlaceholderEvent Target() => section.Placeholder ??= new PlaceholderEvent();
            }
            foreach (var extra in offering.Sections.Where(x => x.Id != 0 && p.Sections.All(s => s.Number != x.Number)).OrderBy(x => x.Number))
                Issue(ReferenceImporter.DifferenceKind, $"section {extra.Number} is not in the file (kept; change the number of sections on the Offering screen)");

            void AddSection(PlaceholderSection s)
            {
                var e = Event(s);
                offering.Sections.Add(new Section
                {
                    Number = s.Number, PlanningSize = s.Size,
                    Provenance = new Provenance { SourceFile = fileName, SourceSheet = file.SampleData ? SampleLabel : null, ImportedAt = now },
                    Placeholder = e.DayPatternId is null && e.HallId is null ? null : e,
                });
                report.Count("Placeholder sections added");
            }
        }

        await db.SaveChangesAsync(ct);
        await ReportImpossibleAsync(term, report, fileName, ct);
        await tx.CommitAsync(ct);
        return report;

        PlaceholderEvent Event(PlaceholderSection s) => new()
        {
            DayPatternId = s.Agreed is { } t ? patterns.Single(x => Same(x.Code, t.Days)).Id : null,
            StartSlot = s.Agreed?.Slot, SessionSlot = s.Agreed?.SessionSlot, HallId = FindHall(halls, s.Hall)?.Id,
        };
        string ShowTime((int Pattern, int Slot, int? Session)? t) => t is not { } x ? "proposed by the system"
            : $"{patterns.Single(p => p.Id == x.Pattern).Code} slot {x.Slot}{(x.Session is { } k ? $", session in slot {k}" : "")}";
        string? HallCode(int? id) => id is null ? null : halls.FirstOrDefault(h => h.Id == id)?.Code ?? $"hall {id} (not active)";
    }

    private static (int Pattern, int Slot, int? Session)? Time(PlaceholderEvent? e) =>
        e is { DayPatternId: { } p, StartSlot: { } s } ? (p, s, e.SessionSlot) : null;

    private static void SetTime(PlaceholderEvent e, (int Pattern, int Slot, int? Session)? t) =>
        (e.DayPatternId, e.StartSlot, e.SessionSlot) = (t?.Pattern, t?.Slot, t?.Session);

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    private static string List(IEnumerable<string> items) => string.Join(", ", items.Distinct().Order(StringComparer.Ordinal));
    private static string Show<T>(T value) => value switch { null => "empty", string s => $"'{s}'", _ => value.ToString() ?? "" };
    private static Hall? FindHall(IEnumerable<Hall> halls, string? name) =>
        name is null ? null : halls.FirstOrDefault(h => Same(h.Code, name) || h.Aliases.Any(a => Same(a.Alias, name)));

    /// <summary>Everything that can be checked in the file itself: no value is guessed or corrected.</summary>
    private static List<string> Check(Term term, PlaceholderFile file, List<DayPattern> patterns, List<Hall> halls, int slotCount)
    {
        var problems = new List<string>();
        bool Allowed(DayPattern p) => term.Kind == TermKind.Summer ? p.ForSummer : p.ForFallSpring;   // HC-012
        if (file.Placeholders.Count == 0) problems.Add("The file has no placeholders.");
        foreach (var twice in file.Placeholders.GroupBy(p => p.Label.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            problems.Add($"{twice.Key}: is in the file {twice.Count()} times.");

        foreach (var p in file.Placeholders)
        {
            void Bad(string text) => problems.Add($"{p.Label}: {text}");
            if (string.IsNullOrWhiteSpace(p.Label)) Bad("the label is empty.");
            if (string.IsNullOrWhiteSpace(p.Title)) Bad("the title is empty.");
            if (p.Codes.Any(string.IsNullOrWhiteSpace)) Bad("a course code is empty.");
            if (file.SampleData && !p.Title.Contains(SampleLabel, StringComparison.OrdinalIgnoreCase)) Bad($"sample data needs '{SampleLabel}' in the title.");
            if (!Enum.IsDefined(p.Mode)) Bad("mode must be Agreed or Proposed (D-09).");
            if (p.MeetingSlots is not (1 or 2)) Bad("meetingSlots must be 1 (90 minutes) or 2 (3-hour block, HC-013).");
            if (p.Bootcamp && p.MeetingSlots != 2) Bad("Bootcamp has two 3-hour blocks, so meetingSlots must be 2 (HC-027).");
            if (p.Bootcamp && !patterns.Any(x => x.SessionDay != TeachingDays.None && Allowed(x)))
                Bad($"there is no Bootcamp day pattern for a {term.Kind} term (HC-027).");
            if (p.Groups.Count == 0) Bad("needs at least one clash group: program, plan and year level (HC-029).");
            foreach (var g in p.Groups)
                if (!Enum.IsDefined(g.Program) || !Enum.IsDefined((PlanVersion)g.Plan) || g.YearLevel is < 1 or > 4)
                    Bad($"there is no clash group for program {g.Program}, plan {g.Plan}, year {g.YearLevel} (D-12, D-15).");
            if (p.Sections.Count == 0) Bad("needs at least one section.");
            foreach (var twice in p.Sections.GroupBy(s => s.Number).Where(g => g.Count() > 1)) Bad($"section {twice.Key} is there {twice.Count()} times.");

            foreach (var s in p.Sections)
            {
                void BadSection(string text) => Bad($"section {s.Number}: {text}");
                if (s.Number < 1) BadSection("the number must be 1 or more.");
                if (s.Size is < 1) BadSection("the size must be 1 or more; leave it out if it is unknown.");
                if (p.Mode == PlaceholderMode.Agreed && s.Agreed is null) BadSection("mode is Agreed, so the agreed time is needed (D-09).");
                if (p.Mode == PlaceholderMode.Proposed && s.Agreed is not null) BadSection("mode is Proposed, so it can't have an agreed time (D-09).");
                if (s.Hall is not null)
                {
                    if (FindHall(halls, s.Hall) is not { } hall) BadSection($"'{s.Hall}' is not an active SCI hall (D-18).");
                    else if (s.Size > hall.Capacity) BadSection($"{s.Size} students don't fit in {hall.Code} ({hall.Capacity} seats, HC-004).");
                }
                if (s.Agreed is not { } t) continue;
                if (patterns.FirstOrDefault(x => Same(x.Code, t.Days)) is not { } pattern) BadSection($"there is no day pattern '{t.Days}' (D-04).");
                else if (!Allowed(pattern)) BadSection($"{pattern.Code} is not used in a {term.Kind} term (HC-012).");
                else if (pattern.SessionDay != TeachingDays.None != p.Bootcamp)
                    BadSection(p.Bootcamp ? $"Bootcamp uses {string.Join(" or ", patterns.Where(x => x.SessionDay != TeachingDays.None).Select(x => x.Code))}, not {pattern.Code} (HC-027)."
                        : $"{pattern.Code} is only for Bootcamp (HC-027).");
                if (t.Slot < 1 || t.Slot + p.MeetingSlots - 1 > slotCount) BadSection($"slot {t.Slot} doesn't fit in the day (HC-013).");
                if (p.Bootcamp ? t.SessionSlot is not { } k || k < 1 || k > slotCount : t.SessionSlot is not null)
                    BadSection(p.Bootcamp ? $"sessionSlot must be 1 to {slotCount} (HC-027)." : "only Bootcamp has a sessionSlot (HC-027).");
            }
        }
        return problems;
    }

    /// <summary>
    /// The label exists already. An SCI course never becomes a placeholder. Another meeting shape would invalidate times already
    /// entered, so it needs replace, no other term with this course, and every section of this term in the file.
    /// </summary>
    private async Task<List<string>> CheckExistingAsync(Term term, PlaceholderCourse p, CourseGroup g, Offering? offering, bool replace, CancellationToken ct)
    {
        if (!g.IsPlaceholder) return [$"{p.Label}: is already an SCI course; use another label (HC-029)."];
        if (g.IsBootcamp == p.Bootcamp && g.MeetingSlots == p.MeetingSlots) return [];
        var shape = $"{p.Label}: was entered as {(g.IsBootcamp ? "Bootcamp" : $"{g.MeetingSlots} slot(s) per meeting")}, the file says {(p.Bootcamp ? "Bootcamp" : $"{p.MeetingSlots} slot(s) per meeting")}";
        if (!replace) return [$"{shape}. Run the command with --replace to change it."];
        if (await db.Offerings.AnyAsync(o => o.CourseGroupId == g.Id && o.TermId != term.Id, ct)) return [$"{shape}, but another term uses it. Use another label."];
        return offering?.Sections.Any(s => p.Sections.All(x => x.Number != s.Number)) == true ? [$"{shape}, but the file doesn't have all its sections."] : [];
    }

    /// <summary>
    /// Says at once what no timetable can solve: two agreed placeholders in one hall at the same time (HC-002), or a section that
    /// can't be placed at all, for example because its hall was made inactive or too small later (HC-004).
    /// </summary>
    private async Task ReportImpossibleAsync(Term term, ImportReport report, string fileName, CancellationToken ct)
    {
        var inst = await new ProblemInstanceBuilder(db).BuildAsync(term.Id, ct: ct);
        var courses = inst.Courses.ToDictionary(c => c.Id);
        var patterns = inst.Patterns.ToDictionary(p => p.Id);
        foreach (var d in inst.Sections.Where(s => courses[s.CourseId].IsPlaceholder).Select(s => Domains.For(inst, s, courses[s.CourseId])).Where(d => d.IsEmpty))
            report.Issue("Can't be placed", $"{d.Course.Label} {d.Section.Number}: check its size, hall and agreed time; no timetable is possible until then", fileName);
        var cells = from s in inst.Sections
                    where s.AgreedTime is not null && inst.Halls.Any(h => h.Id == s.AssignedHallId)
                    let t = s.AgreedTime!.Value
                    from cell in patterns[t.PatternId].Cells(t.Start, courses[s.CourseId].MeetingSlots, t.SessionSlot)
                    select (Name: $"{courses[s.CourseId].Label} {s.Number}", Hall: s.AssignedHallId!.Value, cell.Day, cell.Slot);
        foreach (var clash in cells.GroupBy(c => (c.Hall, c.Day, c.Slot)).Where(g => g.Count() > 1))
            report.Issue("Hall used twice (HC-002)", $"{string.Join(" and ", clash.Select(c => c.Name))} are both in {inst.Halls.Single(h => h.Id == clash.Key.Hall).Code} on {clash.Key.Day}, slot {clash.Key.Slot}; no timetable is possible until one changes", fileName);
    }
}
