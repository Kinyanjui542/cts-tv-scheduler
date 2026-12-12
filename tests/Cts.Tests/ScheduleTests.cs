using Cts.Core;
using Xunit;

namespace Cts.Tests;

public class ScheduleTests
{
    private static readonly TimeZoneInfo Eat = TimeZoneInfo.CreateCustomTimeZone("EAT", TimeSpan.FromHours(3), "EAT", "EAT");

    private static DateTimeOffset Utc(string iso) => DateTimeOffset.Parse(iso, null, System.Globalization.DateTimeStyles.AssumeUniversal);

    private static ScheduleEntry Daily(string id, int h, int m, int seconds, string computer = "main") => new()
    {
        Id = id, Title = id, MediaId = "m", ComputerId = computer,
        StartTime = new TimeOnly(h, m), DurationSeconds = seconds, Recurrence = RecurrenceKind.Daily
    };

    [Fact]
    public void Daily_entry_starts_at_exact_nairobi_wall_clock_time()
    {
        var r = new ScheduleResolver(Eat);
        var occ = r.Expand(new[] { Daily("a", 8, 0, 3600) }, Utc("2026-12-14T00:00:00Z"), Utc("2026-12-15T00:00:00Z"));

        var single = Assert.Single(occ);
        Assert.Equal(Utc("2026-12-14T05:00:00Z"), single.Start);
        Assert.Equal(Utc("2026-12-14T06:00:00Z"), single.End);
    }

    [Fact]
    public void Start_times_do_not_drift_over_a_month()
    {
        var r = new ScheduleResolver(Eat);
        var occ = r.Expand(new[] { Daily("a", 8, 0, 3599) }, Utc("2026-12-01T00:00:00Z"), Utc("2026-12-31T00:00:00Z"));

        Assert.True(occ.Count >= 29);
        Assert.All(occ, o => Assert.Equal(TimeSpan.FromHours(5), o.Start.UtcDateTime.TimeOfDay));
    }

    [Fact]
    public void Weekly_entry_only_runs_on_selected_days()
    {
        var entry = new ScheduleEntry
        {
            Id = "w", Title = "w", MediaId = "m", StartTime = new TimeOnly(10, 0), DurationSeconds = 1800,
            Recurrence = RecurrenceKind.Weekly, Days = new[] { DayOfWeek.Monday, DayOfWeek.Wednesday }
        };
        var occ = new ScheduleResolver(Eat).Expand(new[] { entry }, Utc("2026-12-14T00:00:00Z"), Utc("2026-12-21T00:00:00Z"));

        Assert.Equal(2, occ.Count);
        Assert.Equal(Utc("2026-12-14T07:00:00Z"), occ[0].Start); // Monday
        Assert.Equal(Utc("2026-12-16T07:00:00Z"), occ[1].Start); // Wednesday
    }

    [Fact]
    public void One_time_entry_runs_on_its_date_only()
    {
        var entry = new ScheduleEntry
        {
            Id = "o", Title = "o", MediaId = "m", StartTime = new TimeOnly(20, 0), DurationSeconds = 600,
            Recurrence = RecurrenceKind.Once, Date = new DateOnly(2026, 12, 15)
        };
        var occ = new ScheduleResolver(Eat).Expand(new[] { entry }, Utc("2026-12-13T00:00:00Z"), Utc("2026-12-18T00:00:00Z"));

        var single = Assert.Single(occ);
        Assert.Equal(Utc("2026-12-15T17:00:00Z"), single.Start);
    }

    [Fact]
    public void Programme_crossing_midnight_is_found_from_the_next_day()
    {
        // 23:30 local on Dec 14 for one hour; query window starts at 00:10 local on Dec 15.
        var occ = new ScheduleResolver(Eat).Expand(new[] { Daily("n", 23, 30, 3600) },
            Utc("2026-12-14T21:10:00Z"), Utc("2026-12-14T22:00:00Z"));

        var single = Assert.Single(occ);
        Assert.Equal(Utc("2026-12-14T20:30:00Z"), single.Start);
    }

    [Fact]
    public void Disabled_and_out_of_range_entries_are_ignored()
    {
        var disabled = Daily("d", 8, 0, 600) with { Enabled = false };
        var expired = Daily("e", 8, 0, 600) with { ValidTo = new DateOnly(2026, 12, 10) };
        var occ = new ScheduleResolver(Eat).Expand(new[] { disabled, expired }, Utc("2026-12-14T00:00:00Z"), Utc("2026-12-16T00:00:00Z"));

        Assert.Empty(occ);
    }

    [Fact]
    public void Overlapping_programmes_on_same_computer_are_reported()
    {
        var r = new ScheduleResolver(Eat);
        var occ = r.Expand(new[] { Daily("a", 9, 0, 3600), Daily("b", 9, 30, 3600) },
            Utc("2026-12-14T00:00:00Z"), Utc("2026-12-15T00:00:00Z"));

        var conflict = Assert.Single(ConflictDetector.FindOverlaps(occ));
        Assert.Equal("a", conflict.A.EntryId);
        Assert.Equal("b", conflict.B.EntryId);
    }

    [Fact]
    public void Back_to_back_and_different_computer_programmes_are_not_conflicts()
    {
        var r = new ScheduleResolver(Eat);
        var backToBack = r.Expand(new[] { Daily("a", 9, 0, 1800), Daily("b", 9, 30, 1800) },
            Utc("2026-12-14T00:00:00Z"), Utc("2026-12-15T00:00:00Z"));
        Assert.Empty(ConflictDetector.FindOverlaps(backToBack));

        var otherComputer = r.Expand(new[] { Daily("a", 9, 0, 3600), Daily("b", 9, 30, 3600, computer: "second") },
            Utc("2026-12-14T00:00:00Z"), Utc("2026-12-15T00:00:00Z"));
        Assert.Empty(ConflictDetector.FindOverlaps(otherComputer));
    }

    [Fact]
    public void Path_mapper_applies_per_computer_rules()
    {
        var mapper = new PathMapper(new[]
        {
            new PathMapRule("second", @"D:\Media", @"\\NAS\Media"),
        });

        Assert.Equal(@"\\NAS\Media\films\a.mp4", mapper.Map("second", @"d:\media\films\a.mp4"));
        Assert.Equal(@"D:\Media\films\a.mp4", mapper.Map("main", @"D:\Media\films\a.mp4"));
    }

    [Fact]
    public void Store_round_trips_entries_and_blocks_duplicate_executions()
    {
        using var store = new SqliteStore(":memory:");
        var entry = new ScheduleEntry
        {
            Id = "w", Title = "Weekly show", MediaId = "m", ComputerId = "second",
            StartTime = new TimeOnly(10, 15), DurationSeconds = 1800, Recurrence = RecurrenceKind.Weekly,
            Days = new[] { DayOfWeek.Friday, DayOfWeek.Sunday }, ValidFrom = new DateOnly(2026, 12, 1)
        };
        store.UpsertEntry(entry);

        var loaded = Assert.Single(store.GetEntries());
        Assert.Equal("Weekly show", loaded.Title);
        Assert.Equal("second", loaded.ComputerId);
        Assert.Equal(new TimeOnly(10, 15), loaded.StartTime);
        Assert.Equal(new[] { DayOfWeek.Friday, DayOfWeek.Sunday }, loaded.Days);
        Assert.Equal(new DateOnly(2026, 12, 1), loaded.ValidFrom);
        Assert.Null(loaded.ValidTo);

        var now = DateTimeOffset.UtcNow;
        Assert.True(store.TryBeginExecution("ev1", "starting", now));
        Assert.False(store.TryBeginExecution("ev1", "starting", now));
        Assert.True(store.HasExecution("ev1"));
    }

    [Fact]
    public void Store_saves_media_settings_and_logs()
    {
        using var store = new SqliteStore(":memory:");
        store.UpsertMedia(new MediaItem("m1", "Film", @"D:\Media\film.mp4", 5400));
        store.UpsertMedia(new MediaItem("m1", "Film (renamed)", @"D:\Media\film.mp4", 5400));
        Assert.Equal("Film (renamed)", store.GetMedia("m1")!.Title);
        Assert.Null(store.GetMedia("nope"));

        store.SetSetting("k", "v1");
        store.SetSetting("k", "v2");
        Assert.Equal("v2", store.GetSetting("k"));

        store.AddLog(DateTimeOffset.UtcNow, "Info", LogEvents.ProgrammeStarted, "hello", "main", "ev");
        store.AddLog(DateTimeOffset.UtcNow, "Error", LogEvents.CommandFailed, "bad");
        Assert.Equal(2, store.GetLogs().Count);
        Assert.Single(store.GetLogs(eventType: LogEvents.CommandFailed));
    }
}
