using System.Globalization;
using System.Text;

namespace Cts.Core;

/// <summary>A CSV of what the engine started, skipped or failed to play on one day, for checking or for advertisers.</summary>
public static class PlayReport
{
    private static readonly string[] Events =
    {
        LogEvents.ProgrammeStarted, LogEvents.FillerStarted, LogEvents.ProgrammeMissed,
        LogEvents.ProgrammeSkipped, LogEvents.CommandFailed, LogEvents.MediaMissing
    };

    public static string Csv(IEnumerable<LogRecord> log, DateOnly date, TimeZoneInfo timeZone)
    {
        var csv = new StringBuilder("Date,Time,Event,Details\r\n");
        foreach (var r in log.Where(r => Events.Contains(r.EventType)).OrderBy(r => r.TimestampUtc))
        {
            var local = TimeZoneInfo.ConvertTime(r.TimestampUtc, timeZone);
            if (DateOnly.FromDateTime(local.DateTime) != date) continue;
            csv.Append(local.ToString("yyyy-MM-dd,HH:mm:ss", CultureInfo.InvariantCulture))
               .Append(',').Append(r.EventType)
               .Append(',').Append(Quote(r.Message)).Append("\r\n");
        }
        return csv.ToString();
    }

    private static string Quote(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";
}
