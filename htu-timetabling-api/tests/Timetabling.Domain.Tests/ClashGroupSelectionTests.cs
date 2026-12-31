using Timetabling.Domain;

namespace Timetabling.Domain.Tests;

/// <summary>D-12: the 2026 plan for students admitted from Fall 2026, the 2022 plan for 2022–2025.</summary>
public class ClashGroupSelectionTests
{
    [Theory]
    [InlineData(2026, 1, PlanVersion.Plan2026)]   // Fall 2026/27: first-years are the first 2026-plan intake
    [InlineData(2026, 2, PlanVersion.Plan2022)]
    [InlineData(2026, 4, PlanVersion.Plan2022)]
    [InlineData(2027, 2, PlanVersion.Plan2026)]
    [InlineData(2027, 3, PlanVersion.Plan2022)]
    [InlineData(2029, 4, PlanVersion.Plan2026)]
    [InlineData(2025, 1, PlanVersion.Plan2022)]   // before the 2026 plan existed
    public void Plan_for_year_level(int academicYearStart, int yearLevel, PlanVersion expected) =>
        Assert.Equal(expected, ClashGroupSelection.PlanFor(yearLevel, academicYearStart));
}
