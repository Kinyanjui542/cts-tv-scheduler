namespace Cts.Service;

public sealed class CtsOptions
{
    /// <summary>Empty = C:\ProgramData\CtsTvScheduler\cts.db</summary>
    public string DatabasePath { get; set; } = "";
    /// <summary>Relative paths are resolved against the data folder (next to the database).</summary>
    public string ScheduleFile { get; set; } = "schedule.json";
    /// <summary>Where Now Playing / Next Up JSON is written. Empty = nowplaying.json in the data folder.</summary>
    public string NowPlayingPath { get; set; } = "";
    public string DefaultComputerId { get; set; } = "main";
    public string? FillerMediaId { get; set; }
    public int FadeMs { get; set; } = 500;
    public int ScheduleFilePollSeconds { get; set; } = 10;
    public string RecoveryPolicy { get; set; } = "ResumeCurrentIfWithinSlot";
    public List<VMixComputer> Computers { get; set; } = new();
    public List<PathMap> PathMaps { get; set; } = new();
}

public sealed class VMixComputer
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 8088;
}

public sealed class PathMap
{
    public string ComputerId { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
}
