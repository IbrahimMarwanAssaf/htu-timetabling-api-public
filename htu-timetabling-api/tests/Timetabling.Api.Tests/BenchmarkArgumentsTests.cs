namespace Timetabling.Api.Tests;

/// <summary>Arguments and file name of the benchmark command (D-58), with the runs without a hint (check B4, D-67).</summary>
public class BenchmarkArgumentsTests
{
    private static readonly string[] Main = ["Fall", "T", "600", "--cpsat-seeds", "1,2,3", "--ga-seeds", "1,2,3"];

    private static BenchmarkCommand.Arguments Parse(params string[] extra) => BenchmarkCommand.Parse([.. Main, .. extra])!;

    [Fact]
    public void The_manual_draft_is_the_hint_unless_no_hint_is_given()
    {
        Assert.False(Parse().NoHint);
        var a = Parse("--no-hint", "--save-versions");
        Assert.True(a.NoHint);
        Assert.True(a.SaveVersions);
        Assert.Equal([3, 3], a.Plan.Select(p => p.Seeds.Count));
    }

    [Fact]
    public void No_hint_takes_no_value_and_can_stand_anywhere() =>
        Assert.True(BenchmarkCommand.Parse(["--no-hint", .. Main, "--workers", "4"]) is { NoHint: true, Workers: 4, Term: "Fall" });

    /// <summary>The name of the main benchmark must stay as it is: an interrupted run continues by finding its file.</summary>
    [Fact]
    public void Runs_without_a_hint_get_their_own_file()
    {
        Assert.Equal("benchmark-600s-8w-snap-build", BenchmarkCommand.FileStem(Parse(), "snap", "build"));
        Assert.Equal("benchmark-600s-8w-nohint-snap-build", BenchmarkCommand.FileStem(Parse("--no-hint"), "snap", "build"));
        Assert.Equal("benchmark-600s-50gen-8w-nohint-snap-build",
            BenchmarkCommand.FileStem(Parse("--no-hint", "--generations", "50"), "snap", "build"));
    }

    [Fact]
    public void A_smaller_data_set_gets_its_own_file_and_is_never_saved()   // RPT-010
    {
        Assert.Null(Parse().Percent);
        Assert.Equal("benchmark-600s-8w-25pct-snap-build", BenchmarkCommand.FileStem(Parse("--sections", "25"), "snap", "build"));
        foreach (var wrong in (string[])["0", "100", "x"]) Assert.Null(BenchmarkCommand.Parse([.. Main, "--sections", wrong]));
        Assert.Null(BenchmarkCommand.Parse([.. Main, "--sections", "25", "--save-versions"]));
    }

    [Fact]
    public void A_misspelled_option_is_refused() => Assert.Null(BenchmarkCommand.Parse([.. Main, "--nohint"]));
}
