using System.Globalization;
using System.Text.Json;

namespace Cts.Core;

/// <summary>On-screen titles, using title inputs the operator has already designed in vMix.</summary>
public sealed record TitleSettings
{
    public bool Enabled { get; init; }
    /// <summary>vMix title input (its key) for Now Playing / Coming Up Next.</summary>
    public string? Input { get; init; }
    public string? NowField { get; init; }
    public string? NextField { get; init; }
    /// <summary>vMix overlay channel, 1 to 4.</summary>
    public int Overlay { get; init; } = 1;
    /// <summary>How long after a programme starts the title appears.</summary>
    public int DelaySeconds { get; init; } = 10;
    public int ShowSeconds { get; init; } = 10;
    /// <summary>Show it again this long before the programme ends. 0 = no.</summary>
    public int BeforeEndSeconds { get; init; } = 30;
    public string? LineupInput { get; init; }
    public string? LineupField { get; init; }
    /// <summary>Show the list of coming programmes this often. 0 = never.</summary>
    public int LineupEveryMinutes { get; init; }
}

public sealed record TitleCard(string Key, string Input, IReadOnlyDictionary<string, string> Fields);

/// <summary>A playout target that can also put titles on screen.</summary>
public interface ITitleDriver
{
    Task<PlayoutResult> ShowTitleAsync(string computerId, string input, IReadOnlyDictionary<string, string> fields, int overlay, CancellationToken ct);
    Task<PlayoutResult> HideTitleAsync(string computerId, int overlay, CancellationToken ct);
}

public static class TitlePlanner
{
    /// <summary>
    /// The title that should be on screen at this moment, or null. It depends only on the clock and the
    /// schedule, so a restart cannot leave the timing out of step.
    /// </summary>
    public static TitleCard? CardAt(TitleSettings s, DateTimeOffset now, Occurrence? current,
        IReadOnlyList<Occurrence> upcoming, TimeZoneInfo timeZone)
    {
        if (!s.Enabled || s.ShowSeconds <= 0) return null;
        var show = TimeSpan.FromSeconds(s.ShowSeconds);
        var next = upcoming.FirstOrDefault();

        if (current is not null && !string.IsNullOrEmpty(s.Input))
        {
            var elapsed = now - current.Start;
            var left = current.End - now;
            var delay = TimeSpan.FromSeconds(s.DelaySeconds);
            var beforeEnd = TimeSpan.FromSeconds(s.BeforeEndSeconds);

            var atStart = elapsed >= delay && elapsed < delay + show;
            var nearEnd = s.BeforeEndSeconds > 0 && next is not null && left <= beforeEnd && left > beforeEnd - show;
            if (atStart || nearEnd)
            {
                var fields = new Dictionary<string, string>();
                if (!string.IsNullOrEmpty(s.NowField)) fields[s.NowField] = current.Title;
                if (!string.IsNullOrEmpty(s.NextField)) fields[s.NextField] = next is null ? "" : Line(next, timeZone);
                return new TitleCard($"{(atStart ? "start" : "end")}:{current.EventId}", s.Input, fields);
            }
        }

        if (s.LineupEveryMinutes > 0 && !string.IsNullOrEmpty(s.LineupInput) && !string.IsNullOrEmpty(s.LineupField) && next is not null)
        {
            var period = s.LineupEveryMinutes * 60;
            var seconds = (int)TimeZoneInfo.ConvertTime(now, timeZone).TimeOfDay.TotalSeconds;
            if (seconds % period < s.ShowSeconds)
            {
                var text = string.Join("\n", upcoming.Take(5).Select(o => Line(o, timeZone)));
                return new TitleCard($"lineup:{seconds / period}", s.LineupInput,
                    new Dictionary<string, string> { [s.LineupField] = text });
            }
        }
        return null;
    }

    private static string Line(Occurrence o, TimeZoneInfo timeZone) =>
        TimeZoneInfo.ConvertTime(o.Start, timeZone).ToString("HH:mm", CultureInfo.InvariantCulture) + "  " + o.Title;
}

/// <summary>Puts the planned title on air and takes it off again. What is on screen is remembered across restarts.</summary>
public sealed class TitleRunner
{
    public const string SettingsKey = "titles";
    private const string OnAirKey = "title_on_air"; // computer|overlay|card key

    private readonly SqliteStore _store;
    private readonly ITitleDriver _driver;
    private readonly TimeZoneInfo _timeZone;

    public TitleRunner(SqliteStore store, ITitleDriver driver, TimeZoneInfo timeZone)
    {
        _store = store;
        _driver = driver;
        _timeZone = timeZone;
    }

    public async Task TickAsync(DateTimeOffset now, Occurrence? current, IReadOnlyList<Occurrence> upcoming,
        string computerId, CancellationToken ct = default)
    {
        var json = _store.GetSetting(SettingsKey);
        var settings = string.IsNullOrEmpty(json) ? new TitleSettings() : JsonSerializer.Deserialize<TitleSettings>(json)!;
        var card = TitlePlanner.CardAt(settings, now, current, upcoming, _timeZone);
        var onAir = (_store.GetSetting(OnAirKey) ?? "").Split('|', 3);
        var showing = onAir.Length == 3 ? onAir[2] : null;
        if (card?.Key == showing) return;

        // Take the old title off if nothing replaces it, or the replacement uses another overlay.
        if (showing is not null && (card is null || onAir[1] != settings.Overlay.ToString(CultureInfo.InvariantCulture) || onAir[0] != computerId))
            Check(now, await _driver.HideTitleAsync(onAir[0], int.Parse(onAir[1], CultureInfo.InvariantCulture), ct));

        // Remember first, so a failing vMix is reported once and not on every tick.
        _store.SetSetting(OnAirKey, card is null ? "" : $"{computerId}|{settings.Overlay}|{card.Key}");
        if (card is not null)
            Check(now, await _driver.ShowTitleAsync(computerId, card.Input, card.Fields, settings.Overlay, ct));
    }

    private void Check(DateTimeOffset now, PlayoutResult result)
    {
        if (!result.Success) _store.AddLog(now, "Warning", LogEvents.TitleFailed, "Title: " + result.Message);
    }
}
