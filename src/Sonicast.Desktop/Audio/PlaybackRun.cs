using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Synchronization;

namespace Sonicast.Desktop.Audio;

internal sealed record ApplicationSource(uint ProcessId, DateTime StartedAt, string Label)
{
    public static ApplicationSource SystemAudio { get; } = new(0, default, "System audio");
    public override string ToString() => Label;
}

internal sealed record OutputRequest(string Id, float Volume, double? DelayMilliseconds);

internal sealed record PlaybackRequest(
    ApplicationSource Source,
    OutputRequest[] Outputs,
    float MasterVolume,
    bool Synchronize,
    SyncMode Mode,
    double BufferMilliseconds,
    string? Profile);

internal sealed record PlaybackState(EngineSnapshot? Snapshot = null, bool Running = false,
    string? Error = null, string? Notice = null);

internal sealed class PlaybackRun(CancellationToken stop, CancellationToken exit, float[] initialGains,
    TaskCompletionSource<bool>? startup = null)
{
    private PlaybackState _state = new();
    private float[] _gains = initialGains;
    private int _peakBits;

    public CancellationToken Stop { get; } = stop;
    public CancellationToken Exit { get; } = exit;
    public PlaybackState State => Volatile.Read(ref _state);
    public float[] Gains => Volatile.Read(ref _gains);

    public void Publish(PlaybackState state)
    {
        Volatile.Write(ref _state, state);
        if (startup is not null && !startup.Task.IsCompleted && state.Running && state.Snapshot is { } snapshot &&
            snapshot.Endpoints.Count > 0 &&
            snapshot.Endpoints.All(endpoint => endpoint.State is not (PipelineState.Created or PipelineState.Ready)) &&
            snapshot.Endpoints.Any(endpoint => endpoint.State is PipelineState.Running or PipelineState.MutedNative))
        {
            startup.TrySetResult(true);
        }
    }

    public void SetGains(float[] gains) => Volatile.Write(ref _gains, gains);

    public void PublishPeak(float peak)
    {
        var bits = BitConverter.SingleToInt32Bits(peak);
        var previous = Volatile.Read(ref _peakBits);
        while (bits > previous)
        {
            var observed = Interlocked.CompareExchange(ref _peakBits, bits, previous);
            if (observed == previous)
            {
                break;
            }

            previous = observed;
        }
    }

    public float TakePeak() => BitConverter.Int32BitsToSingle(Interlocked.Exchange(ref _peakBits, 0));
}
