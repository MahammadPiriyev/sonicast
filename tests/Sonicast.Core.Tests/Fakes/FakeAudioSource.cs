using Sonicast.Core.Audio;
using Sonicast.Core.Capture;

namespace Sonicast.Core.Tests.Fakes;

/// <summary>
/// Audio source for engine tests: delegates sample generation to a <see cref="ToneSource"/> (silent until a sink renders)
/// and adds failure injection and lifecycle counters. Not a capture device.
/// </summary>
public sealed class FakeAudioSource : IAudioSource
{
    private readonly ToneSource _tone;
    private int _initializeCount;
    private int _startCount;
    private int _stopCount;
    private int _disposeCount;
    private Exception? _simulatedFault;
    private long _producerThreadAllocatedBytes;

    /// <summary>Creates the source.</summary>
    public FakeAudioSource(double frequencyHz = 440, float amplitude = 0.1f, int sampleRate = 48000, int channels = 2)
    {
        _tone = new ToneSource(frequencyHz, amplitude, sampleRate, channels, null, null, () => new AllocationProbeTimer(this));
    }

    /// <summary>Managed bytes allocated so far by the producer thread, as of its latest timer wait.</summary>
    public long ProducerThreadAllocatedBytes => Volatile.Read(ref _producerThreadAllocatedBytes);

    /// <summary>When true, <see cref="Initialize"/> throws.</summary>
    public bool FailOnInitialize { get; set; }

    /// <summary>When true, <see cref="Start"/> throws.</summary>
    public bool FailOnStart { get; set; }

    /// <summary>Simulates resources awaiting the exit of a producer that missed its shutdown deadline.</summary>
    public bool ShutdownPending { get; set; }

    /// <summary>Number of Initialize calls.</summary>
    public int InitializeCount => Volatile.Read(ref _initializeCount);

    /// <summary>Number of Start calls.</summary>
    public int StartCount => Volatile.Read(ref _startCount);

    /// <summary>Number of explicit Stop calls (Dispose is counted separately).</summary>
    public int StopCount => Volatile.Read(ref _stopCount);

    /// <summary>Number of Dispose calls.</summary>
    public int DisposeCount => Volatile.Read(ref _disposeCount);

    /// <summary>Makes <see cref="Fault"/> non-null, as if the producer thread died.</summary>
    public void SimulateFault(Exception ex) => Volatile.Write(ref _simulatedFault, ex);

    /// <inheritdoc />
    public string Description => "[FAKE] " + _tone.Description;

    /// <inheritdoc />
    public string? CapturedEndpointId { get; init; }

    /// <inheritdoc />
    public AudioFormat Format => _tone.Format;

    /// <inheritdoc />
    public long FramesProduced => _tone.FramesProduced;

    /// <inheritdoc />
    public Exception? Fault => Volatile.Read(ref _simulatedFault) ?? _tone.Fault;

    /// <inheritdoc />
    public void Initialize()
    {
        Interlocked.Increment(ref _initializeCount);
        if (FailOnInitialize)
        {
            throw new InvalidOperationException("Fake source failed to initialize (FailOnInitialize).");
        }

        _tone.Initialize();
    }

    /// <inheritdoc />
    public void Start(IFrameWriter writer)
    {
        Interlocked.Increment(ref _startCount);
        if (FailOnStart)
        {
            throw new InvalidOperationException("Fake source failed to start (FailOnStart).");
        }

        _tone.Start(writer);
    }

    /// <inheritdoc />
    public void Stop()
    {
        Interlocked.Increment(ref _stopCount);
        _tone.Stop();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Interlocked.Increment(ref _disposeCount);
        _tone.Dispose();
    }

    /// <inheritdoc />
    public bool TryCompleteShutdown() => !ShutdownPending;

    // The default pacing, plus one allocation sample per block taken on the producer thread.
    private sealed class AllocationProbeTimer(FakeAudioSource owner) : IProducerTimer
    {
        private readonly SleepProducerTimer _inner = new();

        public void WaitUntil(long timestamp)
        {
            Volatile.Write(ref owner._producerThreadAllocatedBytes, GC.GetAllocatedBytesForCurrentThread());
            _inner.WaitUntil(timestamp);
        }

        public void Dispose() => _inner.Dispose();
    }
}
