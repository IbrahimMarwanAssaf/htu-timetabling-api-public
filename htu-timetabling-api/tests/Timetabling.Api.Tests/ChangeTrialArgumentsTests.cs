using Timetabling.Domain;

namespace Timetabling.Api.Tests;

/// <summary>Arguments of the change-weight trial (SC-013, D-59): a typing error must not start the runs.</summary>
public class ChangeTrialArgumentsTests
{
    private const string Id = "be0b4f45-5cd8-4d58-a1bf-d04536769f97";

    [Fact]
    public void Defaults_are_the_owners_three_weights()
    {
        var a = ChangeTrialCommand.Parse(["Fall", "T", Id, "120", "--unavailable", "4:Mon"])!;
        Assert.Equal([200, 500, 1000], a.Weights);
        Assert.Equal((4, TeachingDays.Mon), a.Unavailable);
        Assert.Equal((120, 1, 8), (a.Seconds, a.Seed, a.Workers));
    }

    [Theory]
    [InlineData("Fall", "T", Id)]
    [InlineData("Fall", "T", "not-an-id", "120")]
    [InlineData("Fall", "T", Id, "601")]
    [InlineData("Fall", "T", Id, "120", "--unavailable", "4:Fri")]
    [InlineData("Fall", "T", Id, "120", "--unavailable", "Mon")]
    [InlineData("Fall", "T", Id, "120", "--weights", "200,200")]
    [InlineData("Fall", "T", Id, "120", "--weights", "10001")]
    [InlineData("Fall", "T", Id, "120", "--seeds", "1")]
    [InlineData("Fall", "T", Id, "120", "--seed")]
    public void Wrong_arguments_are_refused(params string[] args) => Assert.Null(ChangeTrialCommand.Parse(args));
}
