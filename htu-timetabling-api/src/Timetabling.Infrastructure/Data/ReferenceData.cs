using Microsoft.EntityFrameworkCore;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using D = Timetabling.Domain.TeachingDays;

namespace Timetabling.Infrastructure.Data;

/// <summary>
/// Reference data seeded by migrations. Values come from spec v1.0; each block cites its source.
/// Instructors, courses and offerings are not seeded here: they come through the importer.
/// The administrator can edit slots, day patterns, limits and program names (D-83). EF compares this file with the previous
/// model, not with the database, so an edit survives every migration as long as the seeded row is not changed here. A
/// changed value or a new day pattern with its own id would overwrite an edit or collide with one: write such a change
/// by hand in the migration instead.
/// </summary>
internal static class ReferenceData
{
    public static void Seed(ModelBuilder b)
    {
        // D-03: six 90-minute slots 08:30–17:30; slot 6 = overflow (SC-014).
        b.Entity<TimeSlot>().HasData(
            Slot(1, 8, 30), Slot(2, 10, 0), Slot(3, 11, 30), Slot(4, 13, 0), Slot(5, 14, 30), Slot(6, 16, 0, overflow: true));

        // D-04: day pairs for Fall/Spring; Summer patterns as written in the Summer workbook.
        b.Entity<DayPattern>().HasData(
            new DayPattern { Id = 1, Code = "SUN/WED", Days = D.Sun | D.Wed, ForFallSpring = true },
            new DayPattern { Id = 2, Code = "MON/THU", Days = D.Mon | D.Thu, ForFallSpring = true },
            new DayPattern { Id = 3, Code = "SAT/TUE", Days = D.Sat | D.Tue, ForFallSpring = true },
            new DayPattern { Id = 4, Code = "SUN/MON/TUE/WED", Days = D.Sun | D.Mon | D.Tue | D.Wed, ForSummer = true },
            new DayPattern { Id = 5, Code = "MON/WED", Days = D.Mon | D.Wed, ForSummer = true },
            new DayPattern { Id = 6, Code = "THU/SAT", Days = D.Thu | D.Sat, ForSummer = true },
            // HC-027, D-06: the two Bootcamp patterns, two 3-hour blocks and a 1-hour session on a third day;
            // the same in Fall, Spring and Summer (D-65). Only Bootcamp may use them.
            new DayPattern { Id = 7, Code = "SUN/WED+TUE", Days = D.Sun | D.Wed, SessionDay = D.Tue, ForFallSpring = true, ForSummer = true },
            new DayPattern { Id = 8, Code = "MON/THU+SAT", Days = D.Mon | D.Thu, SessionDay = D.Sat, ForFallSpring = true, ForSummer = true });

        // D-18, §13.0: the 12 SCI halls. Capacity 30 unless stated; PCs = capacity.
        var halls = new (int Id, string Code, int Cap, bool Pc, string? Eq, string[] Aliases)[]
        {
            (1, "S-207", 27, false, null, ["S207"]),
            (2, "S-208", 28, true, null, ["S208"]),
            (3, "S-209", 30, false, null, []),
            (4, "S-210", 30, true, null, ["S210"]),
            (5, "S-212", 30, true, "IoT", ["S212", "S-212 TUS"]),
            (6, "S-214", 30, true, "IoT", ["S214"]),
            (7, "W07", 30, true, null, ["W-B07"]),
            (8, "W10", 30, true, null, ["W-B10"]),
            (9, "IJC-01", 35, true, null, ["Iman1", "Iman 7"]),
            (10, "IJC-02", 35, true, null, ["Iman2", "Iman 8"]),
            (11, "IJC-06", 30, false, null, []),
            (12, "N-001", 30, false, null, []),
        };
        b.Entity<Hall>().HasData(halls.Select(h => new Hall
        {
            Id = h.Id, Code = h.Code, Capacity = h.Cap, HasComputers = h.Pc, Equipment = h.Eq, IsActive = true,
        }));
        var aliasId = 0;
        b.Entity<HallAlias>().HasData(halls.SelectMany(h => h.Aliases.Select(a => new HallAlias
        {
            Id = ++aliasId, HallId = h.Id, Alias = a,
        })));

        // §12.4, D-21: rank limits (max sections / max distinct subjects per term).
        b.Entity<RankLimit>().HasData(
            new RankLimit { Rank = Rank.Professor, MaxSections = 3, MaxSubjects = 2 },
            new RankLimit { Rank = Rank.AssociateProfessor, MaxSections = 4, MaxSubjects = 2 },
            new RankLimit { Rank = Rank.AssistantProfessor, MaxSections = 4, MaxSubjects = 2 },
            new RankLimit { Rank = Rank.ProfessorOfPractice, MaxSections = 3, MaxSubjects = 3 },
            new RankLimit { Rank = Rank.Lecturer, MaxSections = 5, MaxSubjects = 3 },
            new RankLimit { Rank = Rank.Instructor, MaxSections = 5, MaxSubjects = 3 },
            new RankLimit { Rank = Rank.AssistantInstructor, MaxSections = 5, MaxSubjects = 3 });

        // D-20, HC-011: 22 for Pearson courses, 24 for all others.
        b.Entity<SectionLimitSetting>().HasData(new SectionLimitSetting { Id = SectionLimitSetting.OnlyId, Pearson = 22, Other = 24 });

        // FR-010, §2.1: the three programs.
        b.Entity<ProgramName>().HasData(
            new ProgramName { Program = StudyProgram.CS, Name = "Computer Science" },
            new ProgramName { Program = StudyProgram.CYS, Name = "Cybersecurity" },
            new ProgramName { Program = StudyProgram.DSAI, Name = "Data Science and Artificial Intelligence" });

        // D-26 default weights; SC-021/022/023 are analyst proposals (§19.2).
        b.Entity<ConstraintTemplate>().HasData(new ConstraintTemplate { Id = 1, Name = "Default (D-26)", IsDefault = true });
        var rules = new (string Rule, int? Weight)[]
        {
            ("HC-001", null), ("HC-002", null), ("HC-004", null), ("HC-006", null), ("HC-008", null), ("HC-009", null),
            ("HC-010", null), ("HC-011", null), ("HC-012", null), ("HC-013", null), ("HC-014", null), ("HC-020", null),
            ("HC-021", null), ("HC-022", null), ("HC-023", null), ("HC-024", null), ("HC-025", null), ("HC-026", null),
            ("HC-027", null), ("HC-028", null), ("HC-029", null), ("HC-030", null),
            ("SC-001", 1000), ("SC-004", 500), ("SC-018", 400), ("SC-019", 300), ("SC-014", 200), ("SC-002", 100),
            ("SC-011", 60), ("SC-020", 40), ("SC-015", 20), ("SC-009", 10),
            ("SC-021", 50), ("SC-022", 2000), ("SC-023", 20),
        };
        b.Entity<RuleSetting>().HasData(rules.Select((r, i) => new RuleSetting
        {
            // SC-021 is off for the 27-12-2026 delivery (D-47, future work).
            Id = i + 1, TemplateId = 1, RuleId = r.Rule, Enabled = r.Rule != "SC-021", Weight = r.Weight,
        }));
    }

    private static TimeSlot Slot(int index, int h, int m, bool overflow = false)
    {
        var start = new TimeOnly(h, m);
        return new TimeSlot { Index = index, Start = start, End = start.AddMinutes(90), IsOverflow = overflow };
    }
}
