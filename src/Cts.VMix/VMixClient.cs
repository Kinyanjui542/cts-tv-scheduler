using System.Xml.Linq;

namespace Cts.VMix;

public sealed record VMixInput(string Key, int Number, string Type, string Title, string State)
{
    /// <summary>Names of the text fields in a title input, e.g. "Headline.Text".</summary>
    public IReadOnlyList<string> TextFields { get; init; } = Array.Empty<string>();
}

public sealed record VMixState(
    string Version,
    IReadOnlyList<VMixInput> Inputs,
    int? ActiveInputNumber,
    bool Streaming,
    bool Recording)
{
    public static VMixState Parse(string xml)
    {
        var root = XDocument.Parse(xml).Root ?? throw new FormatException("Empty vMix state document");

        var inputs = new List<VMixInput>();
        foreach (var el in root.Element("inputs")?.Elements("input") ?? Enumerable.Empty<XElement>())
        {
            inputs.Add(new VMixInput(
                Key: (string?)el.Attribute("key") ?? "",
                Number: int.TryParse((string?)el.Attribute("number"), out var n) ? n : 0,
                Type: (string?)el.Attribute("type") ?? "",
                Title: (string?)el.Attribute("title") ?? "",
                State: (string?)el.Attribute("state") ?? "")
            {
                TextFields = el.Elements("text").Select(t => (string?)t.Attribute("name")).OfType<string>().ToList()
            });
        }

        int? active = int.TryParse(root.Element("active")?.Value, out var a) ? a : null;

        return new VMixState(
            Version: root.Element("version")?.Value ?? "",
            Inputs: inputs,
            ActiveInputNumber: active,
            Streaming: string.Equals(root.Element("streaming")?.Value, "True", StringComparison.OrdinalIgnoreCase),
            Recording: string.Equals(root.Element("recording")?.Value, "True", StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class VMixException : Exception
{
    public VMixException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Thin client over the vMix HTTP Web API (http://host:8088/api/). Only documented shortcut
/// functions are used: AddInput, Play, Pause, Restart, Cut, Fade, RemoveInput, SetText,
/// SetPosition, LoopOn, OverlayInput{1-4}In/Out.
/// </summary>
public sealed class VMixClient
{
    private readonly HttpClient _http;

    /// <param name="http">Must have BaseAddress set, e.g. http://192.168.1.50:8088/</param>
    public VMixClient(HttpClient http) => _http = http;

    public static VMixClient ForHost(string host, int port = 8088, TimeSpan? timeout = null)
    {
        var http = new HttpClient
        {
            BaseAddress = new Uri($"http://{host}:{port}/"),
            Timeout = timeout ?? TimeSpan.FromSeconds(5)
        };
        return new VMixClient(http);
    }

    public async Task<VMixState> GetStateAsync(CancellationToken ct = default)
    {
        var xml = await GetAsync("api/", ct);
        try { return VMixState.Parse(xml); }
        catch (Exception ex) when (ex is System.Xml.XmlException or FormatException)
        {
            throw new VMixException("vMix returned an unreadable state document", ex);
        }
    }

    public async Task SendFunctionAsync(string function, IReadOnlyDictionary<string, string>? args = null, CancellationToken ct = default)
    {
        var url = "api/?Function=" + Uri.EscapeDataString(function);
        if (args is not null)
        {
            foreach (var (k, v) in args)
                url += "&" + Uri.EscapeDataString(k) + "=" + Uri.EscapeDataString(v);
        }
        await GetAsync(url, ct);
    }

    public Task AddVideoInputAsync(string path, CancellationToken ct = default) =>
        SendFunctionAsync("AddInput", new Dictionary<string, string> { ["Value"] = "Video|" + path }, ct);

    public Task PlayAsync(string inputKey, CancellationToken ct = default) => Input("Play", inputKey, ct);
    public Task PauseAsync(string inputKey, CancellationToken ct = default) => Input("Pause", inputKey, ct);
    public Task RestartAsync(string inputKey, CancellationToken ct = default) => Input("Restart", inputKey, ct);
    public Task CutAsync(string inputKey, CancellationToken ct = default) => Input("Cut", inputKey, ct);
    public Task RemoveInputAsync(string inputKey, CancellationToken ct = default) => Input("RemoveInput", inputKey, ct);
    public Task LoopOnAsync(string inputKey, CancellationToken ct = default) => Input("LoopOn", inputKey, ct);

    public Task FadeAsync(string inputKey, int durationMs, CancellationToken ct = default) =>
        SendFunctionAsync("Fade", new Dictionary<string, string>
        {
            ["Input"] = inputKey,
            ["Duration"] = durationMs.ToString(System.Globalization.CultureInfo.InvariantCulture)
        }, ct);

    /// <summary>SetPosition takes the playback position in milliseconds.</summary>
    public Task SetPositionAsync(string inputKey, long positionMs, CancellationToken ct = default) =>
        SendFunctionAsync("SetPosition", new Dictionary<string, string>
        {
            ["Input"] = inputKey,
            ["Value"] = positionMs.ToString(System.Globalization.CultureInfo.InvariantCulture)
        }, ct);

    /// <param name="selectedName">Title text field name, e.g. "Headline.Text".</param>
    public Task SetTextAsync(string inputKey, string selectedName, string value, CancellationToken ct = default) =>
        SendFunctionAsync("SetText", new Dictionary<string, string>
        {
            ["Input"] = inputKey,
            ["SelectedName"] = selectedName,
            ["Value"] = value
        }, ct);

    /// <param name="overlay">1 to 4</param>
    public Task OverlayInAsync(int overlay, string inputKey, CancellationToken ct = default) =>
        Input($"OverlayInput{ValidOverlay(overlay)}In", inputKey, ct);

    public Task OverlayOutAsync(int overlay, CancellationToken ct = default) =>
        SendFunctionAsync($"OverlayInput{ValidOverlay(overlay)}Out", null, ct);

    private static int ValidOverlay(int overlay) =>
        overlay is >= 1 and <= 4 ? overlay : throw new ArgumentOutOfRangeException(nameof(overlay), "Overlay must be 1 to 4");

    private Task Input(string function, string inputKey, CancellationToken ct) =>
        SendFunctionAsync(function, new Dictionary<string, string> { ["Input"] = inputKey }, ct);

    private async Task<string> GetAsync(string relativeUrl, CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(relativeUrl, ct);
            if (!response.IsSuccessStatusCode)
                throw new VMixException($"vMix returned HTTP {(int)response.StatusCode} for {relativeUrl}");
            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (HttpRequestException ex)
        {
            throw new VMixException($"Cannot reach vMix: {ex.Message}", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new VMixException("vMix did not respond in time", ex);
        }
    }
}
