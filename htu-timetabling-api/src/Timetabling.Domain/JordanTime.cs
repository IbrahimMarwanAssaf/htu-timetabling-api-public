using System.Globalization;

namespace Timetabling.Domain;

/// <summary>
/// Times that the server itself writes into a text (version names, Excel and PDF files) are in Jordan time, whatever the
/// clock of the computer it runs on: the Azure machine runs on UTC. Stored times stay UTC; the pages convert them.
/// </summary>
public static class JordanTime
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Amman");

    public static string Text(DateTimeOffset at, string format = "yyyy-MM-dd HH:mm") =>
        TimeZoneInfo.ConvertTime(at, Zone).ToString(format, CultureInfo.InvariantCulture);

    /// <summary>With the zone named, for files that are read outside the system.</summary>
    public static string Labelled(DateTimeOffset at) => $"{Text(at)} (Jordan time)";
}
