using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cts.Core;

/// <summary>
/// An editable copy of schedule.json, used by the dashboard. The engine watches the file, so saving here
/// is all it takes to change what airs.
/// </summary>
public sealed class ScheduleDocument
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    private ScheduleDocument(string path, List<MediaItem> media, List<ScheduleEntry> entries, string? fillerMediaId = null)
    {
        FillerMediaId = fillerMediaId;
        Path = path;
        Media = media;
        Entries = entries;
    }

    public string Path { get; }
    public List<MediaItem> Media { get; }
    public List<ScheduleEntry> Entries { get; }
    /// <summary>Video that plays whenever nothing is scheduled.</summary>
    public string? FillerMediaId { get; set; }

    /// <summary>A missing file gives an empty schedule. A broken file throws, so it is never overwritten.</summary>
    public static ScheduleDocument Load(string path)
    {
        if (!File.Exists(path)) return new ScheduleDocument(path, new(), new());
        try
        {
            var file = JsonSerializer.Deserialize<ScheduleFile>(File.ReadAllText(path), Options);
            return new ScheduleDocument(path, file?.Media ?? new(), file?.Entries ?? new(), file?.FillerMediaId)
            {
                Titles = file?.Titles
            };
        }
        catch (JsonException ex)
        {
            throw new ScheduleFileException($"Schedule file is not valid: {ex.Message}", ex);
        }
    }

    public TitleSettings? Titles { get; set; }

    public void Save()
    {
        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!;
        Directory.CreateDirectory(folder);
        var temp = Path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new ScheduleFile(Media, Entries, FillerMediaId, Titles), Options));
        File.Move(temp, Path, overwrite: true);
    }

    public void Put(MediaItem item)
    {
        var i = Media.FindIndex(m => m.Id == item.Id);
        if (i < 0) Media.Add(item); else Media[i] = item;
    }

    public void Put(ScheduleEntry entry)
    {
        var i = Entries.FindIndex(e => e.Id == entry.Id);
        if (i < 0) Entries.Add(entry); else Entries[i] = entry;
    }

    /// <summary>False if a programme still uses the video.</summary>
    public bool RemoveMedia(string id)
    {
        if (id == FillerMediaId || Entries.Any(e => e.MediaId == id)) return false;
        Media.RemoveAll(m => m.Id == id);
        return true;
    }

    public void RemoveEntry(string id) => Entries.RemoveAll(e => e.Id == id);

    /// <summary>
    /// One programme per video, each starting when the one before ends. <paramref name="first"/> gives the start,
    /// repeat and days; anything that runs past midnight moves to the next day.
    /// </summary>
    public static IReadOnlyList<ScheduleEntry> BackToBack(ScheduleEntry first, IReadOnlyList<MediaItem> videos)
    {
        if (videos.Any(v => v.DurationSeconds <= 0))
            throw new ArgumentException("Every video needs a known length.");
        if (first.Recurrence != RecurrenceKind.Once && videos.Sum(v => (long)v.DurationSeconds) > 86400)
            throw new ArgumentException("A repeating block cannot be longer than 24 hours.");

        var result = new List<ScheduleEntry>();
        long offset = first.StartTime.Hour * 3600 + first.StartTime.Minute * 60 + first.StartTime.Second;
        foreach (var video in videos)
        {
            var day = (int)(offset / 86400);
            result.Add(first with
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = video.Title,
                MediaId = video.Id,
                StartTime = TimeOnly.FromTimeSpan(TimeSpan.FromSeconds(offset % 86400)),
                DurationSeconds = video.DurationSeconds,
                Date = first.Date?.AddDays(day),
                Days = first.Days.Select(d => (DayOfWeek)(((int)d + day) % 7)).ToArray()
            });
            offset += video.DurationSeconds;
        }
        return result;
    }

    /// <summary>Titles of programmes that would overlap this one on the same computer in the next 14 days.</summary>
    public IReadOnlyList<string> OverlapsWith(ScheduleEntry candidate, ScheduleResolver resolver, DateTimeOffset nowUtc)
    {
        var all = Entries.Where(e => e.Id != candidate.Id).Append(candidate);
        return ConflictDetector.FindOverlaps(resolver.Expand(all, nowUtc, nowUtc.AddDays(14)))
            .Where(c => c.A.EntryId == candidate.Id || c.B.EntryId == candidate.Id)
            .Select(c => c.A.EntryId == candidate.Id ? c.B.Title : c.A.Title)
            .Distinct()
            .ToList();
    }
}
