namespace Cts.Core;

/// <summary>One line of the 24-hour rundown, in station time. Gaps are time with nothing scheduled.</summary>
public sealed record RundownRow(TimeSpan From, TimeSpan To, string Title, string? EntryId, bool IsGap, bool Overlaps)
{
    public TimeSpan Length => To - From;
}

public static class Rundown
{
    /// <summary>The whole of one day on one computer, with every gap listed. Slots are cut off at midnight.</summary>
    public static IReadOnlyList<RundownRow> ForDay(
        IEnumerable<ScheduleEntry> entries, DateOnly date, ScheduleResolver resolver, string computerId = "main")
    {
        var midnight = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var from = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(midnight, resolver.TimeZone), TimeSpan.Zero);
        var to = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(midnight.AddDays(1), resolver.TimeZone), TimeSpan.Zero);
        var length = to - from;

        var rows = new List<RundownRow>();
        var covered = TimeSpan.Zero;
        foreach (var o in resolver.Expand(entries, from, to).Where(o => o.ComputerId == computerId))
        {
            var start = o.Start > from ? o.Start - from : TimeSpan.Zero;
            var end = o.End < to ? o.End - from : length;
            if (start > covered) rows.Add(Gap(covered, start));
            rows.Add(new RundownRow(start, end, o.Title, o.EntryId, false, start < covered));
            if (end > covered) covered = end;
        }
        if (covered < length) rows.Add(Gap(covered, length));
        return rows;
    }

    private static RundownRow Gap(TimeSpan from, TimeSpan to) => new(from, to, "GAP", null, true, false);
}
