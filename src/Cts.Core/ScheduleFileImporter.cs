using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cts.Core;

public sealed class ScheduleFileException : Exception
{
    public ScheduleFileException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed record ScheduleFile(List<MediaItem>? Media, List<ScheduleEntry>? Entries, string? FillerMediaId = null, TitleSettings? Titles = null);

public sealed record ImportResult(int MediaCount, int EntryCount, IReadOnlyList<string> Warnings);

/// <summary>
/// Loads media and schedule entries from a JSON file. The file is fully parsed and validated before
/// the database is touched, so a bad edit can never wipe a working schedule.
/// While there is no dashboard, the file is the source of truth: entries removed from it are removed from the schedule.
/// </summary>
public static class ScheduleFileImporter
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static ImportResult Import(SqliteStore store, string json, ScheduleResolver resolver, DateTimeOffset nowUtc)
    {
        ScheduleFile? file;
        try
        {
            file = JsonSerializer.Deserialize<ScheduleFile>(json, Options);
        }
        catch (JsonException ex)
        {
            throw new ScheduleFileException($"Schedule file is not valid: {ex.Message}", ex);
        }
        if (file is null) throw new ScheduleFileException("Schedule file is empty");

        var warnings = new List<string>();
        var media = new List<MediaItem>();
        var mediaIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var m in file.Media ?? new List<MediaItem>())
        {
            if (string.IsNullOrWhiteSpace(m.Id) || string.IsNullOrWhiteSpace(m.Path))
            {
                warnings.Add($"Skipped a media item without an id or path (title: '{m.Title}')");
                continue;
            }
            if (!mediaIds.Add(m.Id))
            {
                warnings.Add($"Skipped duplicate media id '{m.Id}'");
                continue;
            }
            media.Add(m);
        }

        var entries = new List<ScheduleEntry>();
        var entryIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in file.Entries ?? new List<ScheduleEntry>())
        {
            var problem = Validate(e, entryIds);
            if (problem is not null)
            {
                warnings.Add($"Skipped entry '{e.Id}': {problem}");
                continue;
            }
            entryIds.Add(e.Id);

            if (e.MediaId is not null && !mediaIds.Contains(e.MediaId))
                warnings.Add($"Entry '{e.Id}' uses media '{e.MediaId}' which is not in the file; it will fail when it airs");
            if (e.MediaId is null)
                warnings.Add($"Entry '{e.Id}' has no media; it will fail when it airs");

            entries.Add(e);
        }

        foreach (var conflict in ConflictDetector.FindOverlaps(resolver.Expand(entries, nowUtc, nowUtc.AddDays(7)))
                     .DistinctBy(c => (c.A.EntryId, c.B.EntryId)))
        {
            warnings.Add($"Overlap on '{conflict.A.ComputerId}': '{conflict.A.Title}' and '{conflict.B.Title}'");
        }

        // Everything validated: now apply.
        foreach (var m in media) store.UpsertMedia(m);
        store.SetSetting(AutomationEngine.FillerSettingKey, file.FillerMediaId ?? "");
        store.SetSetting(TitleRunner.SettingsKey, file.Titles is null ? "" : JsonSerializer.Serialize(file.Titles));
        foreach (var e in entries) store.UpsertEntry(e);
        foreach (var existing in store.GetEntries())
        {
            if (!entryIds.Contains(existing.Id)) store.DeleteEntry(existing.Id);
        }

        return new ImportResult(media.Count, entries.Count, warnings);
    }

    private static string? Validate(ScheduleEntry e, HashSet<string> accepted)
    {
        if (string.IsNullOrWhiteSpace(e.Id)) return "missing id";
        if (accepted.Contains(e.Id)) return "duplicate id";
        if (e.DurationSeconds <= 0) return "durationSeconds must be greater than 0";
        if (e.Recurrence == RecurrenceKind.Once && e.Date is null) return "one-time entries need a date";
        if (e.Recurrence == RecurrenceKind.Weekly && e.Days.Length == 0) return "weekly entries need at least one day";
        return null;
    }
}
