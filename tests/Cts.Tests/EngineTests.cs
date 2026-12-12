using Cts.Core;
using Xunit;

namespace Cts.Tests;

public class EngineTests
{
    private static readonly TimeZoneInfo Eat = TimeZoneInfo.CreateCustomTimeZone("EAT", TimeSpan.FromHours(3), "EAT", "EAT");

    private static DateTimeOffset Utc(string iso) => DateTimeOffset.Parse(iso, null, System.Globalization.DateTimeStyles.AssumeUniversal);

    private sealed class FakeClock : IClock { public DateTimeOffset UtcNow { get; set; } }

    private sealed class FakeDriver : IPlayoutDriver
    {
        public List<(string Title, TimeSpan Offset)> Started { get; } = new();
        public List<string> Fillers { get; } = new();
        public bool FailNext { get; set; }

        public Task<PlayoutResult> StartAsync(Occurrence o, MediaItem m, TimeSpan offset, CancellationToken ct)
        {
            if (FailNext)
            {
                FailNext = false;
                return Task.FromResult(new PlayoutResult(false, "boom"));
            }
            Started.Add((o.Title, offset));
            return Task.FromResult(new PlayoutResult(true, "ok"));
        }

        public Task<PlayoutResult> StartFillerAsync(string computerId, MediaItem filler, CancellationToken ct)
        {
            Fillers.Add(filler.Id);
            return Task.FromResult(new PlayoutResult(true, "ok"));
        }
    }

    private sealed class Ctx : IDisposable
    {
        public required SqliteStore Store { get; init; }
        public required FakeClock Clock { get; init; }
        public required FakeDriver Driver { get; init; }
        public required AutomationEngine Engine { get; init; }
        public void Dispose() => Store.Dispose();

        public async Task TickAt(string iso)
        {
            Clock.UtcNow = Utc(iso);
            await Engine.TickAsync();
        }
    }

    // A: daily 08:00-09:00 local (05:00-06:00Z); B: daily 09:00-09:30 local (06:00-06:30Z)
    private static ScheduleEntry EntryA => new()
    {
        Id = "a", Title = "A", MediaId = "m1", StartTime = new TimeOnly(8, 0), DurationSeconds = 3600, Recurrence = RecurrenceKind.Daily
    };
    private static ScheduleEntry EntryB => new()
    {
        Id = "b", Title = "B", MediaId = "m2", StartTime = new TimeOnly(9, 0), DurationSeconds = 1800, Recurrence = RecurrenceKind.Daily
    };

    private static Ctx Make(EngineOptions? options = null, SqliteStore? store = null, FakeDriver? driver = null, params ScheduleEntry[] entries)
    {
        store ??= new SqliteStore(":memory:");
        if (store.GetAllMedia().Count == 0)
        {
            store.UpsertMedia(new MediaItem("m1", "Media 1", @"D:\m1.mp4", 3600));
            store.UpsertMedia(new MediaItem("m2", "Media 2", @"D:\m2.mp4", 1800));
            store.UpsertMedia(new MediaItem("f", "Filler", @"D:\filler.mp4", 600, "Filler Content"));
        }
        foreach (var e in entries.Length == 0 ? new[] { EntryA, EntryB } : entries) store.UpsertEntry(e);

        var clock = new FakeClock { UtcNow = Utc("2026-12-14T00:00:00Z") };
        driver ??= new FakeDriver();
        var engine = new AutomationEngine(store, new ScheduleResolver(Eat), driver, clock, options);
        return new Ctx { Store = store, Clock = clock, Driver = driver, Engine = engine };
    }

    [Fact]
    public async Task Programme_starts_on_time_and_only_once()
    {
        using var c = Make();
        await c.TickAt("2026-12-14T04:59:59Z");
        Assert.Empty(c.Driver.Started);

        await c.TickAt("2026-12-14T05:00:00Z");
        await c.TickAt("2026-12-14T05:00:01Z");
        await c.TickAt("2026-12-14T05:30:00Z");

        var started = Assert.Single(c.Driver.Started);
        Assert.Equal("A", started.Title);
        Assert.Equal(TimeSpan.Zero, started.Offset);
    }

    [Fact]
    public async Task Next_programme_starts_at_the_exact_slot_boundary()
    {
        using var c = Make();
        await c.TickAt("2026-12-14T05:00:00Z");
        await c.TickAt("2026-12-14T05:59:59Z");
        Assert.Single(c.Driver.Started);

        await c.TickAt("2026-12-14T06:00:00Z");
        Assert.Equal(new[] { "A", "B" }, c.Driver.Started.Select(s => s.Title).ToArray());
    }

    [Fact]
    public async Task Late_start_inside_a_slot_resumes_at_the_right_position()
    {
        using var c = Make();
        await c.TickAt("2026-12-14T05:10:00Z");

        var started = Assert.Single(c.Driver.Started);
        Assert.Equal("A", started.Title);
        Assert.Equal(TimeSpan.FromMinutes(10), started.Offset);
        Assert.Single(c.Store.GetLogs(eventType: LogEvents.Recovery));
    }

    [Fact]
    public async Task SkipMissed_policy_never_starts_a_programme_late()
    {
        using var c = Make(new EngineOptions { Recovery = RecoveryPolicy.SkipMissed });
        await c.TickAt("2026-12-14T05:10:00Z");

        Assert.Empty(c.Driver.Started);
        Assert.Single(c.Store.GetLogs(eventType: LogEvents.ProgrammeSkipped));
    }

    [Fact]
    public async Task Events_missed_while_offline_are_recorded_not_replayed()
    {
        using var c = Make();
        await c.TickAt("2026-12-14T04:59:00Z");

        // Engine "offline" until 06:10Z: A was missed entirely, B is in progress.
        await c.TickAt("2026-12-14T06:10:00Z");

        var started = Assert.Single(c.Driver.Started);
        Assert.Equal("B", started.Title);
        Assert.Equal(TimeSpan.FromMinutes(10), started.Offset);

        var missed = Assert.Single(c.Store.GetLogs(eventType: LogEvents.ProgrammeMissed));
        Assert.Contains("A", missed.Message);
    }

    [Fact]
    public async Task Restart_does_not_replay_a_programme_that_already_started()
    {
        using var c = Make();
        await c.TickAt("2026-12-14T05:00:00Z");
        Assert.Single(c.Driver.Started);

        // New engine instance on the same database, like the service restarting.
        var driver2 = new FakeDriver();
        var engine2 = new AutomationEngine(c.Store, new ScheduleResolver(Eat), driver2, c.Clock);
        c.Clock.UtcNow = Utc("2026-12-14T05:20:00Z");
        await engine2.TickAsync();

        Assert.Empty(driver2.Started);
    }

    [Fact]
    public async Task Missing_media_logs_an_error_and_falls_back_to_filler()
    {
        var entry = new ScheduleEntry
        {
            Id = "c", Title = "C", MediaId = "does-not-exist", StartTime = new TimeOnly(10, 0),
            DurationSeconds = 1800, Recurrence = RecurrenceKind.Daily
        };
        using var c = Make(new EngineOptions { FillerMediaId = "f" }, entries: new[] { entry });

        await c.TickAt("2026-12-14T07:00:00Z");

        Assert.Empty(c.Driver.Started);
        Assert.Equal(new[] { "f" }, c.Driver.Fillers.ToArray());
        Assert.Single(c.Store.GetLogs(eventType: LogEvents.MediaMissing));
        Assert.Equal("failed", c.Store.GetExecutionStatus(Occurrence.MakeEventId("c", Utc("2026-12-14T07:00:00Z"))));
    }

    [Fact]
    public async Task Driver_failure_is_logged_and_marked_failed()
    {
        using var c = Make();
        c.Driver.FailNext = true;

        await c.TickAt("2026-12-14T05:00:00Z");
        await c.TickAt("2026-12-14T05:00:01Z"); // must not retry-spam the same event

        Assert.Empty(c.Driver.Started);
        Assert.Single(c.Store.GetLogs(eventType: LogEvents.CommandFailed));
        Assert.Equal("failed", c.Store.GetExecutionStatus(Occurrence.MakeEventId("a", Utc("2026-12-14T05:00:00Z"))));
    }

    [Fact]
    public async Task Gap_between_programmes_plays_filler_once_per_gap()
    {
        using var c = Make(new EngineOptions { FillerMediaId = "f" });

        await c.TickAt("2026-12-14T04:00:00Z");
        await c.TickAt("2026-12-14T04:00:01Z");
        await c.TickAt("2026-12-14T04:00:02Z");
        Assert.Single(c.Driver.Fillers);

        await c.TickAt("2026-12-14T05:00:00Z");
        await c.TickAt("2026-12-14T06:00:00Z");
        Assert.Equal(2, c.Driver.Started.Count);
        Assert.Single(c.Driver.Fillers);

        await c.TickAt("2026-12-14T06:30:00Z"); // B has ended, nothing scheduled
        Assert.Equal(2, c.Driver.Fillers.Count);
    }

    [Fact]
    public async Task Paused_engine_starts_nothing_and_resumes_inside_the_slot()
    {
        using var c = Make();
        c.Engine.Pause();

        await c.TickAt("2026-12-14T05:00:00Z");
        Assert.Empty(c.Driver.Started);

        c.Engine.Resume();
        await c.TickAt("2026-12-14T05:00:30Z");

        var started = Assert.Single(c.Driver.Started);
        Assert.Equal(TimeSpan.FromSeconds(30), started.Offset);
    }

    [Fact]
    public async Task Now_playing_and_next_up_are_exported_as_json()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cts-nowplaying-{Guid.NewGuid():N}.json");
        try
        {
            using var c = Make(new EngineOptions { NowPlayingPath = path });
            await c.TickAt("2026-12-14T05:30:00Z");

            Assert.Equal("A", c.Engine.LastNowPlaying!.Now!.Title);
            Assert.Equal("B", c.Engine.LastNowPlaying.Next!.Title);

            var json = File.ReadAllText(path);
            Assert.Contains("\"Title\": \"A\"", json);
            Assert.Contains("\"Title\": \"B\"", json);
            Assert.Contains("+03:00", json);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
