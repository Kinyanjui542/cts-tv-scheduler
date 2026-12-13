namespace Cts.Core;

public enum RecurrenceKind { Once, Daily, Weekly }

public sealed record MediaItem(
    string Id,
    string Title,
    string Path,
    int DurationSeconds,
    string Category = "Films");

public sealed record ScheduleEntry
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string? MediaId { get; init; }
    public string ComputerId { get; init; } = "main";

    /// <summary>Wall-clock start in the scheduler time zone (Africa/Nairobi by default).</summary>
    public TimeOnly StartTime { get; init; }
    public int DurationSeconds { get; init; }

    public RecurrenceKind Recurrence { get; init; } = RecurrenceKind.Once;
    /// <summary>Used when Recurrence is Once.</summary>
    public DateOnly? Date { get; init; }
    /// <summary>Used when Recurrence is Weekly.</summary>
    public DayOfWeek[] Days { get; init; } = Array.Empty<DayOfWeek>();

    public DateOnly? ValidFrom { get; init; }
    public DateOnly? ValidTo { get; init; }
    public bool Enabled { get; init; } = true;
}

/// <summary>One concrete airing of a schedule entry at an exact instant.</summary>
public sealed record Occurrence(
    string EventId,
    string EntryId,
    string Title,
    string? MediaId,
    string ComputerId,
    DateTimeOffset Start,
    DateTimeOffset End)
{
    public static string MakeEventId(string entryId, DateTimeOffset start) =>
        $"{entryId}@{start.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture)}";
}

public sealed record LogRecord(
    long Id,
    DateTimeOffset TimestampUtc,
    string Level,
    string EventType,
    string? ComputerId,
    string? EventId,
    string Message);

public static class LogEvents
{
    public const string EngineStarted = "EngineStarted";
    public const string EngineStopped = "EngineStopped";
    public const string AutomationPaused = "AutomationPaused";
    public const string AutomationResumed = "AutomationResumed";
    public const string ProgrammeStarted = "ProgrammeStarted";
    public const string ProgrammeSkipped = "ProgrammeSkipped";
    public const string ProgrammeMissed = "ProgrammeMissed";
    public const string MediaMissing = "MediaMissing";
    public const string CommandFailed = "CommandFailed";
    public const string FillerStarted = "FillerStarted";
    public const string Recovery = "Recovery";
    public const string EngineError = "EngineError";
    public const string ScheduleImported = "ScheduleImported";
    public const string ScheduleError = "ScheduleError";
    public const string TitleFailed = "TitleFailed";
}
