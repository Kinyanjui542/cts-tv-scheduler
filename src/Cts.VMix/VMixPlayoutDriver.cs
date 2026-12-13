using Cts.Core;

namespace Cts.VMix;

public sealed class TransitionOptions
{
    /// <summary>0 = hard cut, otherwise a fade of this length.</summary>
    public int FadeMs { get; init; } = 500;
    /// <summary>How long to wait for a newly added input to show up in vMix's state.</summary>
    public int InputDiscoveryAttempts { get; init; } = 25;
    public TimeSpan InputDiscoveryDelay { get; init; } = TimeSpan.FromMilliseconds(200);
    /// <summary>Resume offsets shorter than this are ignored.</summary>
    public TimeSpan MinOffset { get; init; } = TimeSpan.FromSeconds(2);
}

/// <summary>Plays media on the vMix computer assigned to each programme.</summary>
public sealed class VMixPlayoutDriver : IPlayoutDriver, ITitleDriver
{
    private readonly Func<string, VMixClient> _clientFor;
    private readonly PathMapper _paths;
    private readonly TransitionOptions _opt;
    private readonly Dictionary<string, string> _programKeyByComputer = new();

    public VMixPlayoutDriver(Func<string, VMixClient> clientFor, PathMapper? paths = null, TransitionOptions? options = null)
    {
        _clientFor = clientFor;
        _paths = paths ?? new PathMapper();
        _opt = options ?? new TransitionOptions();
    }

    public Task<PlayoutResult> StartAsync(Occurrence occurrence, MediaItem media, TimeSpan offset, CancellationToken ct) =>
        PlayAsync(occurrence.ComputerId, media, offset, loop: false, ct);

    public Task<PlayoutResult> StartFillerAsync(string computerId, MediaItem filler, CancellationToken ct) =>
        PlayAsync(computerId, filler, TimeSpan.Zero, loop: true, ct);

    public async Task<PlayoutResult> ShowTitleAsync(string computerId, string input,
        IReadOnlyDictionary<string, string> fields, int overlay, CancellationToken ct)
    {
        try
        {
            var client = _clientFor(computerId);
            foreach (var (field, value) in fields) await client.SetTextAsync(input, field, value, ct);
            await client.OverlayInAsync(overlay, input, ct);
            return new PlayoutResult(true, "Title shown");
        }
        catch (Exception ex) when (ex is VMixException or ArgumentOutOfRangeException)
        {
            return new PlayoutResult(false, ex.Message);
        }
    }

    public async Task<PlayoutResult> HideTitleAsync(string computerId, int overlay, CancellationToken ct)
    {
        try
        {
            await _clientFor(computerId).OverlayOutAsync(overlay, ct);
            return new PlayoutResult(true, "Title hidden");
        }
        catch (Exception ex) when (ex is VMixException or ArgumentOutOfRangeException)
        {
            return new PlayoutResult(false, ex.Message);
        }
    }

    private async Task<PlayoutResult> PlayAsync(string computerId, MediaItem media, TimeSpan offset, bool loop, CancellationToken ct)
    {
        try
        {
            var client = _clientFor(computerId);
            var path = _paths.Map(computerId, media.Path);

            var before = await client.GetStateAsync(ct);
            await client.AddVideoInputAsync(path, ct);

            var added = await WaitForNewInputAsync(client, before, ct);
            if (added is null)
                return new PlayoutResult(false, $"vMix did not report the new input for '{path}' (is the file reachable from that computer?)");

            if (loop) await client.LoopOnAsync(added.Key, ct);
            if (offset >= _opt.MinOffset) await client.SetPositionAsync(added.Key, (long)offset.TotalMilliseconds, ct);
            await client.PlayAsync(added.Key, ct);

            if (_opt.FadeMs > 0) await client.FadeAsync(added.Key, _opt.FadeMs, ct);
            else await client.CutAsync(added.Key, ct);

            // The previous programme input is only removed once the transition has finished.
            if (_programKeyByComputer.TryGetValue(computerId, out var oldKey) && oldKey != added.Key)
            {
                if (_opt.FadeMs > 0) await Task.Delay(_opt.FadeMs + 250, ct);
                try { await client.RemoveInputAsync(oldKey, ct); }
                catch (VMixException) { /* input may already be gone; not fatal */ }
            }
            _programKeyByComputer[computerId] = added.Key;

            return new PlayoutResult(true, $"Playing '{media.Title}' on {computerId}");
        }
        catch (VMixException ex)
        {
            return new PlayoutResult(false, ex.Message);
        }
    }

    private async Task<VMixInput?> WaitForNewInputAsync(VMixClient client, VMixState before, CancellationToken ct)
    {
        var known = before.Inputs.Select(i => i.Key).ToHashSet();
        for (var attempt = 0; attempt < _opt.InputDiscoveryAttempts; attempt++)
        {
            var state = await client.GetStateAsync(ct);
            var added = state.Inputs.FirstOrDefault(i => !known.Contains(i.Key));
            if (added is not null) return added;
            await Task.Delay(_opt.InputDiscoveryDelay, ct);
        }
        return null;
    }
}
