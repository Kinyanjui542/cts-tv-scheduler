using Cts.Core;
using Xunit;

namespace Cts.Tests;

public class RundownTests
{
    private static readonly ScheduleResolver Nairobi = new();
    private static readonly DateOnly Day = new(2026, 12, 14);

    private static ScheduleEntry Entry(string id, int hour, int minutes) => new()
    {
        Id = id, Title = id, MediaId = "m", StartTime = new TimeOnly(hour, 0),
        DurationSeconds = minutes * 60, Recurrence = RecurrenceKind.Daily
    };

    [Fact]
    public void Empty_day_is_one_gap()
    {
        var row = Assert.Single(Rundown.ForDay(Array.Empty<ScheduleEntry>(), Day, Nairobi));
        Assert.True(row.IsGap);
        Assert.Equal(TimeSpan.FromHours(24), row.Length);
    }

    [Fact]
    public void Gaps_overlaps_and_programmes_crossing_midnight_are_shown()
    {
        // "late" starts at 23:00 for two hours, so its second hour is at the top of the day.
        var rows = Rundown.ForDay(new[] { Entry("late", 23, 120), Entry("a", 6, 120), Entry("b", 7, 30) }, Day, Nairobi);

        Assert.Equal(new[] { "late", "GAP", "a", "b", "GAP", "late" }, rows.Select(r => r.Title).ToArray());
        Assert.True(rows[3].Overlaps);
        Assert.Equal(TimeSpan.FromHours(8), rows[4].From);
        Assert.Equal(TimeSpan.FromHours(24), rows[5].To);
    }

    [Fact]
    public void Play_report_keeps_only_that_day_and_quotes_text()
    {
        LogRecord Log(string utc, string type, string message) =>
            new(1, DateTimeOffset.Parse(utc), "Info", type, "main", null, message);

        var csv = PlayReport.Csv(new[]
        {
            Log("2026-12-13T22:00:00Z", LogEvents.ProgrammeStarted, "Started \"News\""), // 01:00 on the 14th
            Log("2026-12-14T22:00:00Z", LogEvents.ProgrammeStarted, "Next day"),
            Log("2026-12-14T05:00:00Z", LogEvents.EngineStarted, "Not a play event"),
        }, Day, Nairobi.TimeZone);

        Assert.Equal("Date,Time,Event,Details\r\n2026-12-14,01:00:00,ProgrammeStarted,\"Started \"\"News\"\"\"\r\n", csv);
    }
}
