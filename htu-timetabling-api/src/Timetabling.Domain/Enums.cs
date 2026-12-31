namespace Timetabling.Domain;

/// <summary>Term types (D-01).</summary>
public enum TermKind { Fall = 1, Spring = 2, Summer = 3 }

/// <summary>Programs of the School of Computing and Informatics.</summary>
public enum StudyProgram { CS = 1, CYS = 2, DSAI = 3 }

/// <summary>Study-plan versions (D-12): 2026 for students admitted from Fall 2026, 2022 for 2022–2025.</summary>
public enum PlanVersion { Plan2022 = 2022, Plan2026 = 2026 }

/// <summary>Pearson qualification level; drives the 22/24 section limit (D-20, HC-011).</summary>
public enum PearsonLevel { None = 0, HNC = 1, HND = 2 }

/// <summary>Academic ranks with limits in spec §12.4 (D-21).</summary>
public enum Rank
{
    Professor = 1,
    AssociateProfessor = 2,
    AssistantProfessor = 3,
    ProfessorOfPractice = 4,
    Lecturer = 5,
    Instructor = 6,
    AssistantInstructor = 7,
}

/// <summary>The instructor's own priority on the form (SC-003).</summary>
public enum PreferencePriority { Time = 1, Course = 2 }

/// <summary>Why an instructor may teach a course group (D-23).</summary>
public enum EligibilitySource { Ticked = 1, TaughtBefore = 2, AllowedByAdmin = 3 }

/// <summary>Where an instructor's Summer availability came from (D-56): "from Summer 2026" or "set by admin".</summary>
public enum SummerAvailabilitySource { Summer2026Workbook = 1, SetByAdmin = 2 }

/// <summary>Timetable version workflow (D-30, D-51, FR-044, FR-059). Superseded = a newer version of the term was published.</summary>
public enum VersionStatus { Draft = 1, UnderReview = 2, Approved = 3, Published = 4, Superseded = 5 }

/// <summary>Where a timetable version came from.</summary>
public enum VersionOrigin { Import = 1, Manual = 2, CpSat = 3, Genetic = 4 }

/// <summary>Weekdays used by HTU (Saturday–Thursday).</summary>
[Flags]
public enum TeachingDays
{
    None = 0, Sat = 1, Sun = 2, Mon = 4, Tue = 8, Wed = 16, Thu = 32,
}

/// <summary>Optimisation engines behind IScheduler (D-36).</summary>
public enum RunEngine { CpSat = 1, Genetic = 2 }

/// <summary>Life cycle of an optimisation run (FR-060).</summary>
public enum RunStatus { Queued = 1, Running = 2, Completed = 3, Failed = 4, Cancelled = 5 }
