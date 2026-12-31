namespace Timetabling.Domain.Tests;

public class JordanTimeTests
{
    [Fact]
    public void Texts_are_in_Jordan_time_whatever_the_clock_of_the_server()
    {
        var at = new DateTimeOffset(2026, 12, 25, 22, 16, 0, TimeSpan.Zero);
        Assert.Equal("2026-12-26 01:16", JordanTime.Text(at));                              // UTC+3, already the next day
        Assert.Equal("2026-12-26 01:16", JordanTime.Text(at.ToOffset(TimeSpan.FromHours(-5))));
        Assert.Equal("2026-12-26 01:16 (Jordan time)", JordanTime.Labelled(at));
    }
}
