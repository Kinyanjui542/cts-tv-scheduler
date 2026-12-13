using System.Net;
using System.Web;
using Cts.Core;
using Cts.VMix;
using Xunit;

namespace Cts.Tests;

public class VMixTests
{
    /// <summary>Stands in for a vMix instance: serves state XML and records Function calls.</summary>
    private sealed class MockVMixHandler : HttpMessageHandler
    {
        private readonly List<(string Key, int Number, string Title)> _inputs = new();
        public List<string> Functions { get; } = new();
        public List<string> Urls { get; } = new();
        public List<string> AddedPaths { get; } = new();
        public bool Offline { get; set; }
        public bool HideNewInputs { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Offline) throw new HttpRequestException("connection refused");

            var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
            var function = query["Function"];
            if (function is null) return Task.FromResult(Ok(StateXml()));

            Urls.Add(request.RequestUri.PathAndQuery);
            Functions.Add(function);

            if (function == "AddInput" && !HideNewInputs)
            {
                var value = query["Value"]!;
                var path = value[(value.IndexOf('|') + 1)..];
                AddedPaths.Add(path);
                _inputs.Add((Guid.NewGuid().ToString(), _inputs.Count + 1, path));
            }
            else if (function == "RemoveInput")
            {
                _inputs.RemoveAll(i => i.Key == query["Input"]);
            }
            return Task.FromResult(Ok(""));
        }

        private string StateXml()
        {
            var inputs = string.Concat(_inputs.Select(i =>
                $"<input key=\"{i.Key}\" number=\"{i.Number}\" type=\"Video\" title=\"{HttpUtility.HtmlAttributeEncode(i.Title)}\" state=\"Paused\">{HttpUtility.HtmlEncode(i.Title)}</input>"));
            return $"<vmix><version>27.0.0.1</version><inputs>{inputs}</inputs><active>1</active><streaming>True</streaming><recording>False</recording></vmix>";
        }

        private static HttpResponseMessage Ok(string body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(body) };
    }

    private static (VMixClient Client, MockVMixHandler Mock) NewClient()
    {
        var mock = new MockVMixHandler();
        return (new VMixClient(new HttpClient(mock) { BaseAddress = new Uri("http://mock-vmix:8088/") }), mock);
    }

    private static (VMixPlayoutDriver Driver, MockVMixHandler Mock) NewDriver(
        int fadeMs = 0, PathMapper? paths = null, int discoveryAttempts = 3)
    {
        var (client, mock) = NewClient();
        var driver = new VMixPlayoutDriver(_ => client, paths,
            new TransitionOptions { FadeMs = fadeMs, InputDiscoveryAttempts = discoveryAttempts, InputDiscoveryDelay = TimeSpan.Zero });
        return (driver, mock);
    }

    private static Occurrence Occ(string computer = "main") => new(
        "ev", "entry", "Show", "m", computer, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1));

    private static readonly MediaItem Media = new("m", "Show", @"D:\Media\show.mp4", 3600);

    [Fact]
    public void State_xml_is_parsed_including_input_guids()
    {
        var state = VMixState.Parse(
            "<vmix><version>27.0.0.1</version><inputs>" +
            "<input key=\"aaa-111\" number=\"1\" type=\"Video\" title=\"Film\" state=\"Running\">Film</input>" +
            "<input key=\"bbb-222\" number=\"2\" type=\"GT\" title=\"Ticker\" state=\"Paused\">Ticker</input>" +
            "</inputs><active>2</active><streaming>True</streaming><recording>False</recording></vmix>");

        Assert.Equal("27.0.0.1", state.Version);
        Assert.Equal(2, state.Inputs.Count);
        Assert.Equal("aaa-111", state.Inputs[0].Key);
        Assert.Equal("GT", state.Inputs[1].Type);
        Assert.Equal(2, state.ActiveInputNumber);
        Assert.True(state.Streaming);
        Assert.False(state.Recording);
    }

    [Fact]
    public async Task Title_text_is_set_before_the_overlay_comes_in()
    {
        var state = VMixState.Parse("<vmix><inputs><input key=\"k\" number=\"1\" type=\"GT\" title=\"T\" state=\"Paused\">T<text index=\"0\" name=\"Headline.Text\">x</text></input></inputs></vmix>");
        Assert.Equal(new[] { "Headline.Text" }, state.Inputs[0].TextFields.ToArray());

        var (driver, mock) = NewDriver();
        await driver.ShowTitleAsync("main", "k", new Dictionary<string, string> { ["Headline.Text"] = "Hi" }, 2, CancellationToken.None);
        await driver.HideTitleAsync("main", 2, CancellationToken.None);

        Assert.Equal(new[] { "SetText", "OverlayInput2In", "OverlayInput2Out" }, mock.Functions.ToArray());
    }

    [Fact]
    public async Task Client_sends_documented_function_names_with_escaped_parameters()
    {
        var (client, mock) = NewClient();

        await client.SetTextAsync("guid-1", "Headline.Text", "Hello World");
        await client.FadeAsync("guid-1", 500);
        await client.OverlayInAsync(2, "guid-1");
        await client.OverlayOutAsync(2);

        Assert.Equal(new[] { "SetText", "Fade", "OverlayInput2In", "OverlayInput2Out" }, mock.Functions.ToArray());
        Assert.Contains("Input=guid-1", mock.Urls[0]);
        Assert.Contains("SelectedName=Headline.Text", mock.Urls[0]);
        Assert.Contains("Value=Hello%20World", mock.Urls[0]);
        Assert.Contains("Duration=500", mock.Urls[1]);
    }

    [Fact]
    public async Task Overlay_number_outside_1_to_4_is_rejected()
    {
        var (client, _) = NewClient();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.OverlayInAsync(5, "x"));
    }

    [Fact]
    public async Task Unreachable_vMix_raises_a_clear_error()
    {
        var (client, mock) = NewClient();
        mock.Offline = true;

        var ex = await Assert.ThrowsAsync<VMixException>(() => client.GetStateAsync());
        Assert.Contains("Cannot reach vMix", ex.Message);
    }

    [Fact]
    public async Task Driver_adds_the_mapped_file_plays_it_and_cuts_to_it()
    {
        var paths = new PathMapper(new[] { new PathMapRule("main", @"D:\Media", @"\\NAS\Media") });
        var (driver, mock) = NewDriver(paths: paths);

        var result = await driver.StartAsync(Occ(), Media, TimeSpan.Zero, CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Equal(new[] { "AddInput", "Play", "Cut" }, mock.Functions.ToArray());
        Assert.Equal(@"\\NAS\Media\show.mp4", mock.AddedPaths.Single());
    }

    [Fact]
    public async Task Driver_uses_a_fade_when_configured()
    {
        var (driver, mock) = NewDriver(fadeMs: 400);

        var result = await driver.StartAsync(Occ(), Media, TimeSpan.Zero, CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Equal(new[] { "AddInput", "Play", "Fade" }, mock.Functions.ToArray());
        Assert.Contains("Duration=400", mock.Urls[2]);
    }

    [Fact]
    public async Task Driver_removes_the_previous_programme_input_after_the_next_one_is_live()
    {
        var (driver, mock) = NewDriver();

        await driver.StartAsync(Occ(), Media, TimeSpan.Zero, CancellationToken.None);
        await driver.StartAsync(Occ(), Media with { Path = @"D:\Media\second.mp4" }, TimeSpan.Zero, CancellationToken.None);

        Assert.Equal(
            new[] { "AddInput", "Play", "Cut", "AddInput", "Play", "Cut", "RemoveInput" },
            mock.Functions.ToArray());
    }

    [Fact]
    public async Task Driver_seeks_when_resuming_mid_slot()
    {
        var (driver, mock) = NewDriver();

        var result = await driver.StartAsync(Occ(), Media, TimeSpan.FromMinutes(10), CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Equal(new[] { "AddInput", "SetPosition", "Play", "Cut" }, mock.Functions.ToArray());
        Assert.Contains("Value=600000", mock.Urls[1]);
    }

    [Fact]
    public async Task Filler_is_looped()
    {
        var (driver, mock) = NewDriver();

        var result = await driver.StartFillerAsync("main", Media, CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Equal(new[] { "AddInput", "LoopOn", "Play", "Cut" }, mock.Functions.ToArray());
    }

    [Fact]
    public async Task Driver_reports_failure_when_vMix_is_unreachable()
    {
        var (driver, mock) = NewDriver();
        mock.Offline = true;

        var result = await driver.StartAsync(Occ(), Media, TimeSpan.Zero, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("Cannot reach vMix", result.Message);
    }

    [Fact]
    public async Task Driver_reports_failure_when_the_input_never_appears()
    {
        var (driver, mock) = NewDriver(discoveryAttempts: 2);
        mock.HideNewInputs = true;

        var result = await driver.StartAsync(Occ(), Media, TimeSpan.Zero, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("did not report", result.Message);
        Assert.DoesNotContain("Play", mock.Functions);
    }

    [Fact]
    public async Task Engine_drives_vMix_end_to_end_with_the_mock()
    {
        var eat = TimeZoneInfo.CreateCustomTimeZone("EAT", TimeSpan.FromHours(3), "EAT", "EAT");
        using var store = new SqliteStore(":memory:");
        store.UpsertMedia(new MediaItem("m", "Show", @"D:\Media\show.mp4", 3600));
        store.UpsertEntry(new ScheduleEntry
        {
            Id = "e", Title = "Show", MediaId = "m", StartTime = new TimeOnly(8, 0),
            DurationSeconds = 3600, Recurrence = RecurrenceKind.Daily
        });

        var (driver, mock) = NewDriver();
        var clock = new EngineClock { UtcNow = DateTimeOffset.Parse("2026-12-14T05:00:00Z") };
        var engine = new AutomationEngine(store, new ScheduleResolver(eat), driver, clock);

        await engine.TickAsync();
        await engine.TickAsync();

        Assert.Equal(new[] { "AddInput", "Play", "Cut" }, mock.Functions.ToArray());
        Assert.Single(store.GetLogs(eventType: LogEvents.ProgrammeStarted));
    }

    private sealed class EngineClock : IClock { public DateTimeOffset UtcNow { get; set; } }
}
