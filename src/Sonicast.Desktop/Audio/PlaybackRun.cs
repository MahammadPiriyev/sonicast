using System.Collections.Concurrent;
using Sonicast.Core.Endpoints;
using Sonicast.Core.Engine;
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
    string? Profile,
    bool AutoReconnect = true);

internal sealed record PlaybackState(EngineSnapshot? Snapshot = null, bool Running = false,
    string? Error = null, string? Notice = null, IReadOnlyList<EndpointInfo>? Inventory = null,
    IReadOnlyList<OutputRoute>? Routes = null, bool Waiting = false);

internal enum OutputLifecycle
{
    Disconnected,
    Available,
    Connecting,
    Active,
    Recovering,
    Failed,
    Protected,
}

internal sealed record OutputRoute(string Id, OutputLifecycle Lifecycle, string? Error);
internal sealed record PlaybackControls(IReadOnlyList<OutputRequest> Outputs, float MasterVolume, bool AutoReconnect);
internal enum SessionEventKind { Endpoint, Default, Suspend, Resume, Retry }
internal readonly record struct SessionEvent(SessionEventKind Kind, string? Id = null, EndpointState State = EndpointState.Unknown);

internal sealed class PlaybackRun(CancellationToken stop, CancellationToken exit, PlaybackControls initial) : IDisposable
{
    private readonly AutoResetEvent _wake = new(false);
    private readonly ConcurrentQueue<SessionEvent> _events = new();
    private PlaybackState _state = new();
    private PlaybackControls _controls = initial;
    private int _peakBits;
    private int _disposed;

    public CancellationToken Stop { get; } = stop;
    public CancellationToken Exit { get; } = exit;
    public PlaybackState State => Volatile.Read(ref _state);
    public PlaybackControls Controls => Volatile.Read(ref _controls);
    public WaitHandle Wake => _wake;

    public void Publish(PlaybackState state) => Volatile.Write(ref _state, state);

    public void SetControls(PlaybackControls controls)
    {
        Volatile.Write(ref _controls, controls);
        Signal();
    }

    public void Post(SessionEvent change)
    {
        if (Volatile.Read(ref _disposed) == 0 && !Stop.IsCancellationRequested)
        {
            _events.Enqueue(change);
            Signal();
        }
    }

    public bool TakeEvent(out SessionEvent change) => _events.TryDequeue(out change);

    private void Signal()
    {
        try
        {
            _wake.Set();
        }
        catch (ObjectDisposedException)
        {
            // A previously dispatched platform callback may finish as the session is disposed.
        }
    }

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

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _wake.Dispose();
        }
    }
}
