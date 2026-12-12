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

    private ScheduleDocument(string path, List<MediaItem> media, List<ScheduleEntry> entries)
    {
        Path = path;
        Media = media;
        Entries = entries;
    }

    public string Path { get; }
    public List<MediaItem> Media { get; }
    public List<ScheduleEntry> Entries { get; }

    /// <summary>A missing file gives an empty schedule. A broken file throws, so it is never overwritten.</summary>
    public static ScheduleDocument Load(string path)
    {
        if (!File.Exists(path)) return new ScheduleDocument(path, new(), new());
        try
        {
            var file = JsonSerializer.Deserialize<ScheduleFile>(File.ReadAllText(path), Options);
            return new ScheduleDocument(path, file?.Media ?? new(), file?.Entries ?? new());
        }
        catch (JsonException ex)
        {
            throw new ScheduleFileException($"Schedule file is not valid: {ex.Message}", ex);
        }
    }

    public void Save()
    {
        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!;
        Directory.CreateDirectory(folder);
        var temp = Path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new ScheduleFile(Media, Entries), Options));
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
        if (Entries.Any(e => e.MediaId == id)) return false;
        Media.RemoveAll(m => m.Id == id);
        return true;
    }

    public void RemoveEntry(string id) => Entries.RemoveAll(e => e.Id == id);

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
