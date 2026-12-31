using Timetabling.Domain.Entities;

namespace Timetabling.Domain;

/// <summary>
/// Which study plan a year level follows in a term (D-12): students admitted from Fall 2026 follow the 2026 plan,
/// earlier students the 2022 plan. In academic year <c>s</c>/<c>s+1</c>, year levels 1…(s − 2025) are on the 2026 plan.
/// Only clash groups of the active plan apply to a term (D-15, HC-024).
/// </summary>
public static class ClashGroupSelection
{
    public const int FirstYearOfPlan2026 = 2026;

    public static PlanVersion PlanFor(int yearLevel, int academicYearStart) =>
        yearLevel <= academicYearStart - (FirstYearOfPlan2026 - 1) ? PlanVersion.Plan2026 : PlanVersion.Plan2022;

    public static bool IsActive(ClashGroup group, Term term) =>
        group.Plan == PlanFor(group.YearLevel, term.AcademicYearStart);
}
