using Cts.Core;
using Xunit;

namespace Cts.Tests;

public sealed class ScheduleDocumentTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cts-doc-" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_dir, "schedule.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static ScheduleEntry Entry(string id, int hour) => new()
    {
        Id = id, Title = id, MediaId = "m1", StartTime = new TimeOnly(hour, 0),
        DurationSeconds = 3600, Recurrence = RecurrenceKind.Daily
    };

    [Fact]
    public void Saved_file_is_accepted_by_the_engine_importer()
    {
        var doc = ScheduleDocument.Load(File_);
        doc.Put(new MediaItem("m1", "Show", @"D:\Media\show.mp4", 3600));
        doc.Put(Entry("a", 8));
        doc.Put(Entry("w", 20) with { Recurrence = RecurrenceKind.Weekly, Days = new[] { DayOfWeek.Friday } });
        doc.Save();

        using var store = new SqliteStore(":memory:");
        var result = ScheduleFileImporter.Import(store, File.ReadAllText(File_), new ScheduleResolver(), DateTimeOffset.UtcNow);

        Assert.Empty(result.Warnings);
        Assert.Equal(2, result.EntryCount);
        Assert.Equal(2, ScheduleDocument.Load(File_).Entries.Count);
    }

    [Fact]
    public void Video_in_use_cannot_be_removed()
    {
        var doc = ScheduleDocument.Load(File_);
        doc.Put(new MediaItem("m1", "Show", "a.mp4", 60));
        doc.Put(Entry("a", 8));

        Assert.False(doc.RemoveMedia("m1"));
        doc.RemoveEntry("a");
        Assert.True(doc.RemoveMedia("m1"));
    }

    [Fact]
    public void Overlaps_are_reported()
    {
        var doc = ScheduleDocument.Load(File_);
        doc.Put(Entry("a", 8));

        Assert.Equal(new[] { "a" }, doc.OverlapsWith(Entry("b", 8), new ScheduleResolver(), DateTimeOffset.UtcNow));
        Assert.Empty(doc.OverlapsWith(Entry("c", 10), new ScheduleResolver(), DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Back_to_back_videos_follow_each_other_across_midnight()
    {
        var first = Entry("x", 23) with { Recurrence = RecurrenceKind.Weekly, Days = new[] { DayOfWeek.Saturday } };
        var videos = new[] { new MediaItem("a", "A", "a.mp4", 3600), new MediaItem("b", "B", "b.mp4", 60) };

        var entries = ScheduleDocument.BackToBack(first, videos);

        Assert.Equal(new TimeOnly(23, 0), entries[0].StartTime);
        Assert.Equal(new TimeOnly(0, 0), entries[1].StartTime);
        Assert.Equal(new[] { DayOfWeek.Sunday }, entries[1].Days);
    }

    [Fact]
    public void Chosen_filler_is_saved_reaches_the_engine_and_cannot_be_removed()
    {
        var doc = ScheduleDocument.Load(File_);
        doc.Put(new MediaItem("f", "Filler", "f.mp4", 60));
        doc.FillerMediaId = "f";
        doc.Save();

        using var store = new SqliteStore(":memory:");
        ScheduleFileImporter.Import(store, File.ReadAllText(File_), new ScheduleResolver(), DateTimeOffset.UtcNow);

        Assert.Equal("f", store.GetSetting(AutomationEngine.FillerSettingKey));
        Assert.False(ScheduleDocument.Load(File_).RemoveMedia("f"));
    }

    [Fact]
    public void Broken_file_is_not_silently_replaced()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(File_, "{ broken");
        Assert.Throws<ScheduleFileException>(() => ScheduleDocument.Load(File_));
    }
}
