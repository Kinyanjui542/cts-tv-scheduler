namespace Cts.Core;

/// <summary>
/// Expands schedule entries into exact occurrences. Every start time is computed from the
/// wall-clock time for its date, so durations never accumulate drift.
/// </summary>
public sealed class ScheduleResolver
{
    private readonly TimeZoneInfo _tz;

    public ScheduleResolver(TimeZoneInfo? timeZone = null)
    {
        _tz = timeZone ?? FindNairobi();
    }

    public TimeZoneInfo TimeZone => _tz;

    public static TimeZoneInfo FindNairobi()
    {
        foreach (var id in new[] { "Africa/Nairobi", "E. Africa Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }
        return TimeZoneInfo.CreateCustomTimeZone("EAT", TimeSpan.FromHours(3), "EAT", "EAT");
    }

    /// <summary>Returns occurrences that overlap [fromUtc, toUtc), sorted by start.</summary>
    public IReadOnlyList<Occurrence> Expand(
        IEnumerable<ScheduleEntry> entries, DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        var list = entries.Where(e => e.Enabled).ToList();
        var result = new List<Occurrence>();

        var firstDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(fromUtc, _tz).DateTime).AddDays(-1);
        var lastDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(toUtc, _tz).DateTime);

        for (var date = firstDate; date <= lastDate; date = date.AddDays(1))
        {
            foreach (var entry in list)
            {
                if (!Matches(entry, date)) continue;

                var localStart = date.ToDateTime(entry.StartTime, DateTimeKind.Unspecified);
                var startUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localStart, _tz), TimeSpan.Zero);
                var endUtc = startUtc.AddSeconds(entry.DurationSeconds);

                if (endUtc <= fromUtc || startUtc >= toUtc) continue;

                result.Add(new Occurrence(
                    Occurrence.MakeEventId(entry.Id, startUtc),
                    entry.Id, entry.Title, entry.MediaId, entry.ComputerId,
                    startUtc, endUtc));
            }
        }

        return result.OrderBy(o => o.Start).ThenBy(o => o.EntryId, StringComparer.Ordinal).ToList();
    }

    private static bool Matches(ScheduleEntry e, DateOnly date)
    {
        if (e.ValidFrom is { } from && date < from) return false;
        if (e.ValidTo is { } to && date > to) return false;

        return e.Recurrence switch
        {
            RecurrenceKind.Once => e.Date == date,
            RecurrenceKind.Daily => true,
            RecurrenceKind.Weekly => e.Days.Contains(date.DayOfWeek),
            _ => false
        };
    }
}

public sealed record Conflict(Occurrence A, Occurrence B);

public static class ConflictDetector
{
    /// <summary>Finds occurrences on the same vMix computer whose time slots overlap.</summary>
    public static IReadOnlyList<Conflict> FindOverlaps(IEnumerable<Occurrence> occurrences)
    {
        var conflicts = new List<Conflict>();
        foreach (var group in occurrences.GroupBy(o => o.ComputerId))
        {
            var sorted = group.OrderBy(o => o.Start).ToList();
            for (var i = 0; i < sorted.Count; i++)
            {
                for (var j = i + 1; j < sorted.Count; j++)
                {
                    if (sorted[j].Start >= sorted[i].End) break;
                    conflicts.Add(new Conflict(sorted[i], sorted[j]));
                }
            }
        }
        return conflicts;
    }
}

/// <summary>Per-machine media path mapping, because the scheduler PC's paths may differ from a vMix PC's.</summary>
public sealed record PathMapRule(string ComputerId, string From, string To);

public sealed class PathMapper
{
    private readonly IReadOnlyList<PathMapRule> _rules;

    public PathMapper(IEnumerable<PathMapRule>? rules = null)
    {
        _rules = (rules ?? Array.Empty<PathMapRule>()).ToList();
    }

    public string Map(string computerId, string path)
    {
        foreach (var rule in _rules)
        {
            if (!string.Equals(rule.ComputerId, computerId, StringComparison.OrdinalIgnoreCase)) continue;
            if (path.StartsWith(rule.From, StringComparison.OrdinalIgnoreCase))
                return rule.To + path.Substring(rule.From.Length);
        }
        return path;
    }
}
