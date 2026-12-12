using Cts.Core;
using Xunit;

namespace Cts.Tests;

public class ImporterTests
{
    private static readonly TimeZoneInfo Eat = TimeZoneInfo.CreateCustomTimeZone("EAT", TimeSpan.FromHours(3), "EAT", "EAT");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-14T00:00:00Z");

    private const string Valid = """
        {
          // comments and trailing commas are allowed
          "media": [
            { "id": "m1", "title": "Morning Show", "path": "D:\\Media\\morning.mp4", "durationSeconds": 3600, "category": "Television Programmes" },
            { "id": "f",  "title": "Filler", "path": "D:\\Media\\filler.mp4", "durationSeconds": 600 },
          ],
          "entries": [
            { "id": "morning", "title": "Morning Show", "mediaId": "m1", "computerId": "main",
              "startTime": "08:00:00", "durationSeconds": 3600, "recurrence": "Daily" },
            { "id": "friday", "title": "Friday Special", "mediaId": "m1",
              "startTime": "20:00:00", "durationSeconds": 3600, "recurrence": "Weekly", "days": ["Friday", "Saturday"] },
            { "id": "launch", "title": "Launch", "mediaId": "m1",
              "startTime": "12:00:00", "durationSeconds": 1800, "recurrence": "Once", "date": "2026-12-20" }
          ]
        }
        """;

    private static ImportResult Import(SqliteStore store, string json) =>
        ScheduleFileImporter.Import(store, json, new ScheduleResolver(Eat), Now);

    [Fact]
    public void Valid_file_is_imported_with_enums_times_and_dates_parsed()
    {
        using var store = new SqliteStore(":memory:");
        var result = Import(store, Valid);

        Assert.Equal(2, result.MediaCount);
        Assert.Equal(3, result.EntryCount);
        Assert.Empty(result.Warnings);

        var entries = store.GetEntries().ToDictionary(e => e.Id);
        Assert.Equal(new TimeOnly(8, 0), entries["morning"].StartTime);
        Assert.Equal(RecurrenceKind.Daily, entries["morning"].Recurrence);
        Assert.Equal(new[] { DayOfWeek.Friday, DayOfWeek.Saturday }, entries["friday"].Days);
        Assert.Equal(new DateOnly(2026, 12, 20), entries["launch"].Date);
        Assert.Equal("main", entries["friday"].ComputerId); // default
        Assert.Equal("Films", store.GetMedia("f")!.Category); // default
    }

    [Fact]
    public void Entries_removed_from_the_file_are_removed_from_the_schedule()
    {
        using var store = new SqliteStore(":memory:");
        Import(store, Valid);

        Import(store, """
            { "media": [ { "id": "m1", "title": "T", "path": "D:\\a.mp4", "durationSeconds": 60 } ],
              "entries": [ { "id": "morning", "title": "Morning Show", "mediaId": "m1",
                             "startTime": "08:00:00", "durationSeconds": 3600, "recurrence": "Daily" } ] }
            """);

        Assert.Equal(new[] { "morning" }, store.GetEntries().Select(e => e.Id).ToArray());
    }

    [Fact]
    public void Broken_json_throws_and_leaves_the_existing_schedule_untouched()
    {
        using var store = new SqliteStore(":memory:");
        Import(store, Valid);

        var ex = Assert.Throws<ScheduleFileException>(() => Import(store, "{ \"entries\": [ { \"id\": "));
        Assert.Contains("not valid", ex.Message);
        Assert.Equal(3, store.GetEntries().Count);
    }

    [Fact]
    public void Invalid_entries_are_skipped_with_a_warning_and_others_still_import()
    {
        using var store = new SqliteStore(":memory:");
        var result = Import(store, """
            { "media": [ { "id": "m1", "title": "T", "path": "D:\\a.mp4", "durationSeconds": 60 } ],
              "entries": [
                { "id": "ok", "title": "OK", "mediaId": "m1", "startTime": "08:00:00", "durationSeconds": 600, "recurrence": "Daily" },
                { "id": "zero", "title": "Zero", "mediaId": "m1", "startTime": "09:00:00", "durationSeconds": 0, "recurrence": "Daily" },
                { "id": "nodays", "title": "No days", "mediaId": "m1", "startTime": "10:00:00", "durationSeconds": 600, "recurrence": "Weekly" },
                { "id": "nodate", "title": "No date", "mediaId": "m1", "startTime": "11:00:00", "durationSeconds": 600, "recurrence": "Once" },
                { "id": "ok", "title": "Dup", "mediaId": "m1", "startTime": "12:00:00", "durationSeconds": 600, "recurrence": "Daily" }
              ] }
            """);

        Assert.Equal(new[] { "ok" }, store.GetEntries().Select(e => e.Id).ToArray());
        Assert.Equal(4, result.Warnings.Count(w => w.StartsWith("Skipped entry")));
    }

    [Fact]
    public void Unknown_media_and_overlaps_produce_warnings()
    {
        using var store = new SqliteStore(":memory:");
        var result = Import(store, """
            { "media": [ { "id": "m1", "title": "T", "path": "D:\\a.mp4", "durationSeconds": 60 } ],
              "entries": [
                { "id": "a", "title": "A", "mediaId": "m1", "startTime": "09:00:00", "durationSeconds": 3600, "recurrence": "Daily" },
                { "id": "b", "title": "B", "mediaId": "ghost", "startTime": "09:30:00", "durationSeconds": 3600, "recurrence": "Daily" }
              ] }
            """);

        Assert.Equal(2, store.GetEntries().Count);
        Assert.Contains(result.Warnings, w => w.Contains("ghost"));
        Assert.Single(result.Warnings, w => w.StartsWith("Overlap on 'main'"));
    }
}
