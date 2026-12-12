using Cts.Core;
using Cts.VMix;
using Microsoft.Extensions.Options;

namespace Cts.Service;

/// <summary>Hosts the automation engine and keeps the schedule in sync with schedule.json.</summary>
public sealed class EngineWorker : BackgroundService
{
    private readonly CtsOptions _opt;
    private readonly ILogger<EngineWorker> _log;

    private string? _lastFileStamp;

    public EngineWorker(IOptions<CtsOptions> options, ILogger<EngineWorker> log)
    {
        _opt = options.Value;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var dbPath = string.IsNullOrWhiteSpace(_opt.DatabasePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CtsTvScheduler", "cts.db")
            : _opt.DatabasePath;
        var dataDir = Path.GetDirectoryName(Path.GetFullPath(dbPath))!;
        Directory.CreateDirectory(dataDir);

        var schedulePath = Path.IsPathRooted(_opt.ScheduleFile) ? _opt.ScheduleFile : Path.Combine(dataDir, _opt.ScheduleFile);
        var nowPlayingPath = string.IsNullOrWhiteSpace(_opt.NowPlayingPath) ? Path.Combine(dataDir, "nowplaying.json") : _opt.NowPlayingPath;

        _log.LogInformation("CTS engine starting. Database: {Db}. Schedule file: {Schedule}", dbPath, schedulePath);

        using var store = new SqliteStore(dbPath);
        var resolver = new ScheduleResolver();

        var clients = _opt.Computers.ToDictionary(
            c => c.Id, c => VMixClient.ForHost(c.Host, c.Port), StringComparer.OrdinalIgnoreCase);
        if (clients.Count == 0)
            _log.LogWarning("No vMix computers are configured (Cts:Computers). Programmes will fail until one is added.");

        var driver = new VMixPlayoutDriver(
            id => clients.TryGetValue(id, out var client)
                ? client
                : throw new VMixException($"No vMix computer with id '{id}' is configured"),
            new PathMapper(_opt.PathMaps.Select(p => new PathMapRule(p.ComputerId, p.From, p.To))),
            new TransitionOptions { FadeMs = _opt.FadeMs });

        var policy = Enum.TryParse<RecoveryPolicy>(_opt.RecoveryPolicy, ignoreCase: true, out var parsed)
            ? parsed
            : RecoveryPolicy.ResumeCurrentIfWithinSlot;

        var engine = new AutomationEngine(store, resolver, driver, new SystemClock(), new EngineOptions
        {
            Recovery = policy,
            FillerMediaId = string.IsNullOrWhiteSpace(_opt.FillerMediaId) ? null : _opt.FillerMediaId,
            DefaultComputerId = _opt.DefaultComputerId,
            NowPlayingPath = nowPlayingPath
        });

        // Load the schedule before the first tick so a restart picks up exactly where it should.
        TryImport(store, resolver, schedulePath);

        var watcher = WatchScheduleFileAsync(store, resolver, schedulePath, ct);
        await engine.RunAsync(ct);
        await watcher;
    }

    private async Task WatchScheduleFileAsync(SqliteStore store, ScheduleResolver resolver, string path, CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(2, _opt.ScheduleFilePollSeconds)));
            while (await timer.WaitForNextTickAsync(ct))
                TryImport(store, resolver, path);
        }
        catch (OperationCanceledException) { }
    }

    private void TryImport(SqliteStore store, ScheduleResolver resolver, string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                if (_lastFileStamp != "missing")
                {
                    _lastFileStamp = "missing";
                    _log.LogWarning("Schedule file not found: {Path}. Keeping the schedule already stored.", path);
                }
                return;
            }

            var info = new FileInfo(path);
            var stamp = $"{info.LastWriteTimeUtc.Ticks}:{info.Length}";
            if (stamp == _lastFileStamp) return;

            var result = ScheduleFileImporter.Import(store, File.ReadAllText(path), resolver, DateTimeOffset.UtcNow);
            _lastFileStamp = stamp;

            var message = $"Schedule loaded: {result.EntryCount} entries, {result.MediaCount} media items, {result.Warnings.Count} warnings";
            _log.LogInformation("{Message}", message);
            store.AddLog(DateTimeOffset.UtcNow, "Info", LogEvents.ScheduleImported, message);
            foreach (var w in result.Warnings)
            {
                _log.LogWarning("Schedule: {Warning}", w);
                store.AddLog(DateTimeOffset.UtcNow, "Warning", LogEvents.ScheduleImported, w);
            }
        }
        catch (Exception ex) when (ex is ScheduleFileException or IOException or UnauthorizedAccessException)
        {
            // Remember the stamp so the same broken file is not reported every poll; fixing it changes the stamp.
            try
            {
                var info = new FileInfo(path);
                _lastFileStamp = $"{info.LastWriteTimeUtc.Ticks}:{info.Length}";
            }
            catch (IOException) { }

            _log.LogError("Schedule file rejected, keeping the previous schedule: {Error}", ex.Message);
            store.AddLog(DateTimeOffset.UtcNow, "Error", LogEvents.ScheduleError, ex.Message);
        }
    }
}
