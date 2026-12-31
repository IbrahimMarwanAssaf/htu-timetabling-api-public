using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Timetabling.Domain;
using Timetabling.Domain.Entities;
using Timetabling.Infrastructure.Data;

namespace Timetabling.Api.Tests;

/// <summary>The seeded reference data must match spec v1.0 (§13.0, §12.4, D-03, D-26). No database needed.</summary>
public class ReferenceDataTests
{
    private static List<T> Seed<T>()
    {
        var options = new DbContextOptionsBuilder<TimetablingDbContext>()
            .UseNpgsql("Host=unused").UseSnakeCaseNamingConvention().Options;
        using var db = new TimetablingDbContext(options);
        return db.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model.FindEntityType(typeof(T))!.GetSeedData()
            .Select(row =>
            {
                var item = Activator.CreateInstance<T>();
                foreach (var (k, v) in row) typeof(T).GetProperty(k)!.SetValue(item, v);
                return item;
            }).ToList();
    }

    [Fact]
    public void Halls_match_spec_13_0()
    {
        var halls = Seed<Hall>().ToDictionary(h => h.Code);
        Assert.Equal(12, halls.Count);
        Assert.Equal(27, halls["S-207"].Capacity);
        Assert.Equal(28, halls["S-208"].Capacity);
        Assert.Equal(35, halls["IJC-01"].Capacity);
        Assert.Equal(35, halls["IJC-02"].Capacity);
        Assert.Equal(["IJC-01", "IJC-02", "S-208", "S-210", "S-212", "S-214", "W07", "W10"],
            halls.Values.Where(h => h.HasComputers).Select(h => h.Code).Order());
        Assert.Equal(["S-212", "S-214"], halls.Values.Where(h => h.Equipment == "IoT").Select(h => h.Code).Order());
    }

    [Theory]
    [InlineData(Rank.Professor, 3, 2)]
    [InlineData(Rank.AssociateProfessor, 4, 2)]
    [InlineData(Rank.AssistantProfessor, 4, 2)]
    [InlineData(Rank.ProfessorOfPractice, 3, 3)]
    [InlineData(Rank.Lecturer, 5, 3)]
    [InlineData(Rank.Instructor, 5, 3)]
    [InlineData(Rank.AssistantInstructor, 5, 3)]
    public void Rank_limits_match_D21(Rank rank, int maxSections, int maxSubjects)
    {
        var limit = Seed<RankLimit>().Single(r => r.Rank == rank);
        Assert.Equal(maxSections, limit.MaxSections);
        Assert.Equal(maxSubjects, limit.MaxSubjects);
    }

    [Fact]
    public void Six_slots_with_overflow_last_D03()
    {
        var slots = Seed<TimeSlot>().OrderBy(s => s.Index).ToList();
        Assert.Equal(6, slots.Count);
        Assert.Equal(new TimeOnly(8, 30), slots[0].Start);
        Assert.Equal(new TimeOnly(17, 30), slots[5].End);
        Assert.True(slots[5].IsOverflow);
        Assert.Single(slots, s => s.IsOverflow);
    }

    [Theory]
    [InlineData("SC-001", 1000)]
    [InlineData("SC-004", 500)]
    [InlineData("SC-018", 400)]
    [InlineData("SC-019", 300)]
    [InlineData("SC-014", 200)]
    [InlineData("SC-002", 100)]
    [InlineData("SC-011", 60)]
    [InlineData("SC-020", 40)]
    [InlineData("SC-015", 20)]
    [InlineData("SC-009", 10)]
    public void Default_weights_match_D26(string rule, int weight)
        => Assert.Equal(weight, Seed<RuleSetting>().Single(r => r.RuleId == rule).Weight);
}
