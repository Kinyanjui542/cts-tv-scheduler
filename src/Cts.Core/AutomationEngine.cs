using System.Globalization;
using System.Text.Json;

namespace Cts.Core;

public interface IClock { DateTimeOffset UtcNow { get; } }

public sealed class SystemClock : IClock { public DateTimeOffset UtcNow => DateTimeOffset.UtcNow; }

public sealed record PlayoutResult(bool Success, string Message);

/// <summary>Abstraction over the playout target (vMix). Lets the engine be tested without vMix.</summary>
public interface IPlayoutDriver
{
    /// <param name="offset">How far into the programme to start (non-zero when recovering mid-slot).</param>
    Task<PlayoutResult> StartAsync(Occurrence occurrence, MediaItem media, TimeSpan offset, CancellationToken ct);
    Task<PlayoutResult> StartFillerAsync(string computerId, MediaItem filler, CancellationToken ct);
}

public enum RecoveryPolicy
{
    /// <summary>If the engine starts (or resumes) inside a slot, start that programme at the correct position. Older events are only recorded as missed.</summary>
    ResumeCurrentIfWithinSlot,
    /// <summary>Never start a programme late; wait for the next scheduled start.</summary>
    SkipMissed
}

public sealed class EngineOptions
{
    /// <summary>A start within this delay of the scheduled time counts as on time.</summary>
    public TimeSpan StartTolerance { get; init; } = TimeSpan.FromSeconds(5);
    public RecoveryPolicy Recovery { get; init; } = RecoveryPolicy.ResumeCurrentIfWithinSlot;
    public string? FillerMediaId { get; init; }
    public string DefaultComputerId { get; init; } = "main";
    /// <summary>If set, Now Playing / Next Up JSON is written here (atomically).</summary>
    public string? NowPlayingPath { get; init; }
    public TimeSpan TickInterval { get; init; } = TimeSpan.FromMilliseconds(500);
}

public sealed record ProgrammeInfo(string EventId, string Title, string? MediaId, string ComputerId, string Start, string End);

public sealed record NowPlayingInfo(ProgrammeInfo? Now, ProgrammeInfo? Next, string UpdatedLocal, string TimeZone);

public sealed class AutomationEngine
{
    private const string LastTickKey = "last_tick_utc";
    /// <summary>Filler chosen in schedule.json; it wins over the one in the service settings.</summary>
    public const string FillerSettingKey = "filler_media_id";

    private string? FillerId =>
        _store.GetSetting(FillerSettingKey) is { Length: > 0 } chosen ? chosen : _opt.FillerMediaId;

    private readonly SqliteStore _store;
    private readonly ScheduleResolver _resolver;
    private readonly IPlayoutDriver _driver;
    private readonly IClock _clock;
    private readonly EngineOptions _opt;

    private readonly TitleRunner? _titles;
    private bool _fillerActive;
    private string? _lastNowPlayingKey;

    public AutomationEngine(SqliteStore store, ScheduleResolver resolver, IPlayoutDriver driver,
        IClock? clock = null, EngineOptions? options = null)
    {
        _store = store;
        _resolver = resolver;
        _driver = driver;
        _clock = clock ?? new SystemClock();
        _opt = options ?? new EngineOptions();
        if (driver is ITitleDriver titles) _titles = new TitleRunner(store, titles, resolver.TimeZone);
    }

    public bool Paused { get; private set; }
    public NowPlayingInfo? LastNowPlaying { get; private set; }

    public void Pause()
    {
        if (Paused) return;
        Paused = true;
        _store.AddLog(_clock.UtcNow, "Info", LogEvents.AutomationPaused, "Automation paused by operator");
    }

    public void Resume()
    {
        if (!Paused) return;
        Paused = false;
        _store.AddLog(_clock.UtcNow, "Info", LogEvents.AutomationResumed, "Automation resumed by operator");
    }

    public async Task RunAsync(CancellationToken ct)
    {
        _store.AddLog(_clock.UtcNow, "Info", LogEvents.EngineStarted, "Automation engine started");
        try
        {
            using var timer = new PeriodicTimer(_opt.TickInterval);
            do
            {
                try { await TickAsync(ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    _store.AddLog(_clock.UtcNow, "Error", LogEvents.EngineError, ex.Message);
                }
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { }
        finally
        {
            _store.AddLog(_clock.UtcNow, "Info", LogEvents.EngineStopped, "Automation engine stopped");
        }
    }

    /// <summary>One scheduling pass. Public so it can be driven deterministically in tests.</summary>
    public async Task TickAsync(CancellationToken ct = default)
    {
        if (Paused) return;

        var now = _clock.UtcNow;
        var lastTick = ReadLastTick();
        _store.SetSetting(LastTickKey, now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));

        var occurrences = _resolver.Expand(_store.GetEntries(), now.AddDays(-1), now.AddDays(1));
        var current = occurrences
            .Where(o => o.Start <= now && now < o.End)
            .OrderByDescending(o => o.Start)
            .FirstOrDefault();
        var next = occurrences.FirstOrDefault(o => o.Start > now);

        // Events whose start passed while the engine was offline or paused are recorded, never replayed.
        if (lastTick is { } lt)
        {
            foreach (var o in occurrences.Where(o => o.Start > lt && o.Start <= now && o.EventId != current?.EventId))
            {
                if (_store.TryBeginExecution(o.EventId, "missed", now, "Engine was offline or paused at start time"))
                {
                    _store.AddLog(now, "Warning", LogEvents.ProgrammeMissed,
                        $"Missed '{o.Title}' scheduled for {FormatLocal(o.Start)}", o.ComputerId, o.EventId);
                }
            }
        }

        if (current is not null)
        {
            if (!_store.HasExecution(current.EventId))
            {
                var late = now - current.Start;
                var onTime = late <= _opt.StartTolerance;
                if (onTime || _opt.Recovery == RecoveryPolicy.ResumeCurrentIfWithinSlot)
                {
                    await StartOccurrenceAsync(current, now, onTime ? TimeSpan.Zero : late, ct);
                }
                else if (_store.TryBeginExecution(current.EventId, "missed", now, "Started too late and recovery policy is SkipMissed"))
                {
                    _store.AddLog(now, "Warning", LogEvents.ProgrammeSkipped,
                        $"Skipped '{current.Title}': too late to start ({late.TotalSeconds:F0}s)", current.ComputerId, current.EventId);
                }
            }
        }
        else if (FillerId is not null && !_fillerActive)
        {
            await StartFillerAsync(now, "No programme scheduled", ct);
        }

        PublishNowPlaying(now, current, next);

        if (_titles is not null)
        {
            // Only name a programme that really is on air.
            var onAir = current is not null && _store.GetExecutionStatus(current.EventId) == "playing" ? current : null;
            var upcoming = occurrences.Where(o => o.Start > now).ToList();
            await _titles.TickAsync(now, onAir, upcoming, current?.ComputerId ?? _opt.DefaultComputerId, ct);
        }
    }

    private async Task StartOccurrenceAsync(Occurrence occ, DateTimeOffset now, TimeSpan offset, CancellationToken ct)
    {
        var detail = offset > TimeSpan.Zero ? $"Late start, resumed {offset.TotalSeconds:F0}s into slot" : null;
        if (!_store.TryBeginExecution(occ.EventId, "starting", now, detail)) return; // already claimed

        if (offset > TimeSpan.Zero)
        {
            _store.AddLog(now, "Warning", LogEvents.Recovery,
                $"Recovering '{occ.Title}': starting {offset.TotalSeconds:F0}s into the slot", occ.ComputerId, occ.EventId);
        }

        var media = occ.MediaId is null ? null : _store.GetMedia(occ.MediaId);
        PlayoutResult result;
        if (media is null)
        {
            result = new PlayoutResult(false, "Media item not found in library");
            _store.AddLog(now, "Error", LogEvents.MediaMissing,
                $"No media for '{occ.Title}' (media id: {occ.MediaId ?? "none"})", occ.ComputerId, occ.EventId);
        }
        else
        {
            try { result = await _driver.StartAsync(occ, media, offset, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result = new PlayoutResult(false, ex.Message);
            }
        }

        if (result.Success)
        {
            _fillerActive = false;
            _store.SetExecutionStatus(occ.EventId, "playing");
            _store.AddLog(now, "Info", LogEvents.ProgrammeStarted, $"Started '{occ.Title}'", occ.ComputerId, occ.EventId);
            return;
        }

        if (media is not null)
        {
            _store.AddLog(now, "Error", LogEvents.CommandFailed,
                $"Could not start '{occ.Title}': {result.Message}", occ.ComputerId, occ.EventId);
        }

        _store.SetExecutionStatus(occ.EventId, "failed", result.Message);
        if (FillerId is not null)
        {
            await StartFillerAsync(now, $"Fallback for failed '{occ.Title}'", ct, occ.ComputerId);
        }
    }

    private async Task StartFillerAsync(DateTimeOffset now, string reason, CancellationToken ct, string? computerId = null)
    {
        var computer = computerId ?? _opt.DefaultComputerId;
        var filler = FillerId is null ? null : _store.GetMedia(FillerId);
        _fillerActive = true; // do not retry every tick; reset when a programme starts successfully

        if (filler is null)
        {
            _store.AddLog(now, "Error", LogEvents.MediaMissing, $"Filler media '{FillerId}' not found", computer);
            return;
        }

        PlayoutResult result;
        try { result = await _driver.StartFillerAsync(computer, filler, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = new PlayoutResult(false, ex.Message);
        }

        if (result.Success)
            _store.AddLog(now, "Info", LogEvents.FillerStarted, $"Filler '{filler.Title}' started. {reason}", computer);
        else
            _store.AddLog(now, "Error", LogEvents.CommandFailed, $"Filler failed: {result.Message}", computer);
    }

    private DateTimeOffset? ReadLastTick()
    {
        var s = _store.GetSetting(LastTickKey);
        return s is null ? null : DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    }

    private string FormatLocal(DateTimeOffset utc) =>
        TimeZoneInfo.ConvertTime(utc, _resolver.TimeZone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private ProgrammeInfo? ToInfo(Occurrence? o) => o is null ? null : new ProgrammeInfo(
        o.EventId, o.Title, o.MediaId, o.ComputerId,
        TimeZoneInfo.ConvertTime(o.Start, _resolver.TimeZone).ToString("o", CultureInfo.InvariantCulture),
        TimeZoneInfo.ConvertTime(o.End, _resolver.TimeZone).ToString("o", CultureInfo.InvariantCulture));

    private void PublishNowPlaying(DateTimeOffset now, Occurrence? current, Occurrence? next)
    {
        var key = $"{current?.EventId}|{next?.EventId}";
        if (key == _lastNowPlayingKey) return;
        _lastNowPlayingKey = key;

        LastNowPlaying = new NowPlayingInfo(ToInfo(current), ToInfo(next),
            TimeZoneInfo.ConvertTime(now, _resolver.TimeZone).ToString("o", CultureInfo.InvariantCulture),
            _resolver.TimeZone.Id);

        if (_opt.NowPlayingPath is null) return;
        try
        {
            var json = JsonSerializer.Serialize(LastNowPlaying, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            var tmp = _opt.NowPlayingPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _opt.NowPlayingPath, overwrite: true);
        }
        catch (Exception ex)
        {
            _store.AddLog(now, "Warning", LogEvents.EngineError, $"Could not write Now Playing file: {ex.Message}");
        }
    }
}
