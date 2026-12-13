using Cts.Core;
using Xunit;

namespace Cts.Tests;

public class TitleTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-14T10:00:00Z");

    private static Occurrence Occ(string id, int fromMinutes, int minutes) =>
        new(id, id, id, "m", "main", Start.AddMinutes(fromMinutes), Start.AddMinutes(fromMinutes + minutes));

    private static readonly TitleSettings Settings = new()
    {
        Enabled = true, Input = "title", NowField = "Now.Text", NextField = "Next.Text"
    };

    private static TitleCard? At(int seconds, TitleSettings? s = null) => TitlePlanner.CardAt(
        s ?? Settings, Start.AddSeconds(seconds), Occ("film", 0, 30), new[] { Occ("news", 30, 15) }, Utc);

    [Fact]
    public void Title_shows_after_the_start_and_again_before_the_end()
    {
        Assert.Null(At(5));
        var card = At(12)!;
        Assert.Equal("film", card.Fields["Now.Text"]);
        Assert.Equal("10:30  news", card.Fields["Next.Text"]);
        Assert.Null(At(25));
        Assert.NotNull(At(30 * 60 - 25));
        Assert.Null(At(30 * 60 - 15));
    }

    [Fact]
    public void Nothing_shows_when_switched_off() => Assert.Null(At(12, Settings with { Enabled = false }));

    [Fact]
    public void Lineup_shows_on_its_interval()
    {
        var s = Settings with { LineupInput = "list", LineupField = "List.Text", LineupEveryMinutes = 15 };
        var card = At(15 * 60 + 3, s)!;
        Assert.Equal("list", card.Input);
        Assert.Equal("10:30  news", card.Fields["List.Text"]);
    }

    private sealed class FakeTitles : ITitleDriver
    {
        public List<string> Calls { get; } = new();
        public Task<PlayoutResult> ShowTitleAsync(string c, string input, IReadOnlyDictionary<string, string> f, int overlay, CancellationToken ct)
        {
            Calls.Add($"show {overlay}");
            return Task.FromResult(new PlayoutResult(true, ""));
        }
        public Task<PlayoutResult> HideTitleAsync(string c, int overlay, CancellationToken ct)
        {
            Calls.Add($"hide {overlay}");
            return Task.FromResult(new PlayoutResult(true, ""));
        }
    }

    [Fact]
    public async Task Runner_shows_once_hides_once_and_clears_a_title_left_by_a_restart()
    {
        using var store = new SqliteStore(":memory:");
        store.SetSetting(TitleRunner.SettingsKey, System.Text.Json.JsonSerializer.Serialize(Settings));
        var driver = new FakeTitles();
        var film = Occ("film", 0, 30);
        var none = Array.Empty<Occurrence>();

        var runner = new TitleRunner(store, driver, Utc);
        await runner.TickAsync(Start.AddSeconds(11), film, none, "main");
        await runner.TickAsync(Start.AddSeconds(12), film, none, "main");
        // A new runner stands in for a restarted engine.
        await new TitleRunner(store, driver, Utc).TickAsync(Start.AddMinutes(5), film, none, "main");
        await runner.TickAsync(Start.AddMinutes(6), film, none, "main");

        Assert.Equal(new[] { "show 1", "hide 1" }, driver.Calls.ToArray());
    }

    [Fact]
    public void Title_settings_are_saved_and_reach_the_engine()
    {
        var path = Path.Combine(Path.GetTempPath(), "cts-titles-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var doc = ScheduleDocument.Load(path);
            doc.Titles = Settings;
            doc.Save();

            Assert.Equal(Settings, ScheduleDocument.Load(path).Titles);
            using var store = new SqliteStore(":memory:");
            ScheduleFileImporter.Import(store, File.ReadAllText(path), new ScheduleResolver(), Start);
            Assert.Contains("title", store.GetSetting(TitleRunner.SettingsKey));
        }
        finally { File.Delete(path); }
    }
}
