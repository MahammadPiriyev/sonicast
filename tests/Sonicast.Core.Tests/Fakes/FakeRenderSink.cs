using System.Diagnostics;
using System.Runtime.InteropServices;
using Sonicast.Core.Audio;
using Sonicast.Core.Rendering;

namespace Sonicast.Core.Tests.Fakes;

/// <summary>How a <see cref="FakeRenderSink"/> misbehaves while waiting for a buffer request.</summary>
public enum StallMode
{
    /// <summary>Healthy: a buffer request is signalled every period.</summary>
    None,

    /// <summary>The device stopped requesting data: every wait times out (returns false) after the requested timeout.</summary>
    ReturnFalse,

    /// <summary>The wait never returns (hung driver call) until <see cref="FakeRenderSink.EndStall"/> is called.</summary>
    Block,
}

/// <summary>
/// In-memory render sink for engine tests. It is NOT a physical device: its ID starts with <c>fake:</c>, it is never
/// listed by any endpoint catalog, and it produces no sound. A Stopwatch paces <see cref="WaitForBufferRequest"/> so
/// the pipeline consumes roughly real time (one period of frames per period). Recording state is readable from the
/// test thread; buffers are preallocated so the sink itself does not allocate on the pipeline thread.
/// </summary>
public sealed class FakeRenderSink : IRenderSink
{
    /// <summary>HRESULT AUDCLNT_E_DEVICE_INVALIDATED.</summary>
    public const int DeviceInvalidatedHResult = unchecked((int)0x88890004);

    private readonly int _channels;
    private readonly int _channelMask;
    private readonly int _bufferFrames;
    private readonly long _periodTicks;
    private readonly int _periodMilliseconds;
    private readonly float[] _last;
    private readonly object _lastLock = new();
    // Intentionally never disposed: a pipeline thread blocked in a simulated hung wait may still use it after Dispose.
#pragma warning disable CA2213
    private readonly ManualResetEventSlim _release = new(true);
#pragma warning restore CA2213
    private int _lastCount;
    private int _lastHead;
    private long _nextDue;
    private AudioFormat _format;
    private int _periodFrames;
    private volatile int _manualStall = (int)StallMode.None;
    private int _peakBits;
    private long _framesWritten;
    private long _writeCalls;
    private long _nonSilentSamples;
    private long _overWrites;
    private long _renderThreadAllocatedBytes;
    private int _initializeCount;
    private int _startCount;
    private int _stopCount;
    private int _disposeCount;
    private int _open;

    /// <summary>Creates a fake sink.</summary>
    /// <param name="endpointId">Exact endpoint ID (should start with <c>fake:</c>).</param>
    /// <param name="channels">Endpoint channel count.</param>
    /// <param name="channelMask">Speaker mask, 0 when unknown. Defaults to the stereo mask.</param>
    /// <param name="bufferFrames">Total device buffer frames (scratch sizing only).</param>
    /// <param name="periodMilliseconds">Interval at which a buffer request is signalled.</param>
    /// <param name="capturedSamples">Number of most recent interleaved samples kept for inspection.</param>
    public FakeRenderSink(string endpointId, int channels = 2, int channelMask = 0x3, int bufferFrames = 960,
        int periodMilliseconds = 10, int capturedSamples = 2048)
    {
        EndpointId = endpointId;
        _channels = channels;
        _channelMask = channelMask;
        _bufferFrames = bufferFrames;
        _periodMilliseconds = periodMilliseconds;
        _periodTicks = Stopwatch.Frequency * periodMilliseconds / 1000;
        _last = new float[capturedSamples];
    }

    /// <summary>Always false: documents that a fake is never a physical endpoint.</summary>
    public bool IsPhysicalDevice => false;

    /// <summary>When true, <see cref="Initialize"/> throws (endpoint unavailable).</summary>
    public bool FailOnInitialize { get; set; }

    /// <summary>
    /// When true, <see cref="Initialize"/> acquires its simulated stream (<see cref="IsOpen"/>) and then throws,
    /// modelling a partial initialization failure that leaves a resource to release.
    /// </summary>
    public bool FailAfterOpenOnInitialize { get; set; }

    /// <summary>True between a (possibly partial) <see cref="Initialize"/> and <see cref="Dispose"/>.</summary>
    public bool IsOpen => Volatile.Read(ref _open) != 0;

    /// <summary>OS stream latency to report (Estimated in the engine), or null.</summary>
    public double? StreamLatency { get; set; }

    /// <summary>Optional callback to observe render-thread preparation in lifecycle tests.</summary>
    public Func<bool>? OnPrepareRenderThread { get; set; }

    /// <summary>Optional callback to observe render-thread cleanup in lifecycle tests.</summary>
    public Action? OnStop { get; set; }

    /// <summary>When set, the sink reports this sample rate instead of the requested one (format mismatch).</summary>
    public int? ReportedSampleRateOverride { get; set; }

    /// <summary>When set, the (N+1)-th <see cref="Write"/> throws a device-invalidated COMException (N writes succeed).</summary>
    public int? ThrowAfterNWrites { get; set; }

    /// <summary>When set, once N writes happened the sink stalls with <see cref="StallKind"/>.</summary>
    public int? StallAfterNWrites { get; set; }

    /// <summary>Behaviour used when <see cref="StallAfterNWrites"/> triggers.</summary>
    public StallMode StallKind { get; set; } = StallMode.ReturnFalse;

    /// <inheritdoc />
    public string EndpointId { get; }

    /// <inheritdoc />
    public string DisplayName => "[FAKE] " + EndpointId;

    /// <inheritdoc />
    public AudioFormat Format => _format;

    /// <inheritdoc />
    public int BufferFrames => _bufferFrames;

    /// <inheritdoc />
    public double? StreamLatencyMilliseconds => StreamLatency;

    /// <summary>Number of Initialize calls.</summary>
    public int InitializeCount => Volatile.Read(ref _initializeCount);

    /// <summary>Number of Start calls.</summary>
    public int StartCount => Volatile.Read(ref _startCount);

    /// <summary>Number of Stop calls.</summary>
    public int StopCount => Volatile.Read(ref _stopCount);

    /// <summary>Number of Dispose calls (the engine must dispose each sink exactly once).</summary>
    public int DisposeCount => Volatile.Read(ref _disposeCount);

    /// <summary>Frames received through Write (interleaved samples / channels), including the silent pre-fill.</summary>
    public long FramesWritten => Interlocked.Read(ref _framesWritten);

    /// <summary>Number of Write calls, including the pre-fill.</summary>
    public long WriteCalls => Interlocked.Read(ref _writeCalls);

    /// <summary>Samples with a non-zero value received so far.</summary>
    public long NonSilentSamples => Interlocked.Read(ref _nonSilentSamples);

    /// <summary>Writes that exceeded the frames offered by <see cref="GetWritableFrames"/> (contract violations).</summary>
    public long OverWrites => Interlocked.Read(ref _overWrites);

    /// <summary>Managed bytes allocated so far by the pipeline thread, as of its latest buffer wait.</summary>
    public long RenderThreadAllocatedBytes => Volatile.Read(ref _renderThreadAllocatedBytes);

    /// <summary>Largest absolute sample value written since construction or the last <see cref="ResetPeak"/>.</summary>
    public float Peak => BitConverter.Int32BitsToSingle(Volatile.Read(ref _peakBits));

    /// <summary>Resets <see cref="Peak"/> to zero.</summary>
    public void ResetPeak() => Volatile.Write(ref _peakBits, 0);

    /// <summary>Copies the most recent samples (oldest first) into a new array.</summary>
    public float[] CopyLastSamples()
    {
        lock (_lastLock)
        {
            var result = new float[_lastCount];
            for (var i = 0; i < _lastCount; i++)
            {
                result[i] = _last[(_lastHead - _lastCount + i + _last.Length) % _last.Length];
            }

            return result;
        }
    }

    /// <summary>Starts a manual stall now (e.g. a paused consumer). Pair with <see cref="EndStall"/>.</summary>
    public void BeginStall(StallMode mode)
    {
        if (mode == StallMode.Block)
        {
            _release.Reset();
        }

        _manualStall = (int)mode;
    }

    /// <summary>Ends a manual stall and releases a blocked waiter.</summary>
    public void EndStall()
    {
        _manualStall = (int)StallMode.None;
        StallAfterNWrites = null;
        _release.Set();
    }

    /// <inheritdoc />
    public void Initialize(int sampleRate)
    {
        Interlocked.Increment(ref _initializeCount);
        if (FailOnInitialize)
        {
            throw new InvalidOperationException("Fake endpoint is unavailable (FailOnInitialize).");
        }

        Volatile.Write(ref _open, 1);
        if (FailAfterOpenOnInitialize)
        {
            throw new InvalidOperationException("Fake endpoint failed after opening its stream (FailAfterOpenOnInitialize).");
        }

        _format = new AudioFormat(ReportedSampleRateOverride ?? sampleRate, _channels, SampleType.Float, 32, _channelMask);
        _periodFrames = Math.Min(_bufferFrames, Math.Max(1, sampleRate * _periodMilliseconds / 1000));
        _nextDue = Stopwatch.GetTimestamp() + _periodTicks;
    }

    /// <inheritdoc />
    public bool PrepareRenderThread() => OnPrepareRenderThread?.Invoke() ?? false;

    /// <inheritdoc />
    public void Start()
    {
        Interlocked.Increment(ref _startCount);
        _nextDue = Stopwatch.GetTimestamp() + _periodTicks;
    }

    /// <inheritdoc />
    public void Stop()
    {
        OnStop?.Invoke();
        Interlocked.Increment(ref _stopCount);
    }

    /// <inheritdoc />
    public bool WaitForBufferRequest(int timeoutMilliseconds)
    {
        // Sampled once per render cycle, on the pipeline thread itself, so a test can tell what that thread allocated.
        Volatile.Write(ref _renderThreadAllocatedBytes, GC.GetAllocatedBytesForCurrentThread());
        var deadline = Stopwatch.GetTimestamp() + (Stopwatch.Frequency * timeoutMilliseconds / 1000);
        while (true)
        {
            var mode = CurrentStall();
            if (mode == StallMode.Block)
            {
                _release.Wait();
                _nextDue = Stopwatch.GetTimestamp() + _periodTicks;
                continue;
            }

            var now = Stopwatch.GetTimestamp();
            if (mode == StallMode.ReturnFalse)
            {
                if (now >= deadline)
                {
                    return false;
                }

                Thread.Sleep(1);
                continue;
            }

            if (now >= _nextDue)
            {
                // Catch up after scheduler jitter so the average rate stays real time; resync after a long gap.
                _nextDue = now - _nextDue > 5 * _periodTicks ? now + _periodTicks : _nextDue + _periodTicks;
                return true;
            }

            if (now >= deadline)
            {
                return false;
            }

            Thread.Sleep(1);
        }
    }

    /// <inheritdoc />
    public int GetWritableFrames() => _periodFrames;

    /// <inheritdoc />
    public int GetPaddingFrames() => _bufferFrames - _periodFrames;

    /// <inheritdoc />
    public void Write(ReadOnlySpan<float> interleaved)
    {
        var calls = Interlocked.Read(ref _writeCalls);
        if (ThrowAfterNWrites is { } limit && calls >= limit)
        {
            throw new COMException("Fake device invalidated.", DeviceInvalidatedHResult);
        }

        var frames = interleaved.Length / _channels;
        if (interleaved.Length % _channels != 0 || frames > _periodFrames)
        {
            Interlocked.Increment(ref _overWrites);
        }

        var peak = 0f;
        var nonSilent = 0;
        foreach (var sample in interleaved)
        {
            var abs = Math.Abs(sample);
            if (abs > 0f)
            {
                nonSilent++;
                if (abs > peak)
                {
                    peak = abs;
                }
            }
        }

        RaisePeak(peak);
        Interlocked.Add(ref _nonSilentSamples, nonSilent);

        lock (_lastLock)
        {
            var tail = interleaved.Length > _last.Length ? interleaved[^_last.Length..] : interleaved;
            foreach (var s in tail)
            {
                _last[_lastHead] = s;
                _lastHead = (_lastHead + 1) % _last.Length;
            }

            _lastCount = Math.Min(_last.Length, _lastCount + tail.Length);
        }

        Interlocked.Add(ref _framesWritten, frames);
        Interlocked.Increment(ref _writeCalls);
    }

    /// <inheritdoc />
    public bool TryGetTiming(out RenderTiming timing)
    {
        timing = default;
        return false;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Interlocked.Increment(ref _disposeCount);
        Volatile.Write(ref _open, 0);
        _release.Set();
    }

    // Raise-only CAS so a concurrent ResetPeak from the test thread is never overwritten with a stale maximum.
    private void RaisePeak(float candidate)
    {
        while (true)
        {
            var currentBits = Volatile.Read(ref _peakBits);
            if (candidate <= BitConverter.Int32BitsToSingle(currentBits))
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _peakBits, BitConverter.SingleToInt32Bits(candidate), currentBits) == currentBits)
            {
                return;
            }
        }
    }

    private StallMode CurrentStall()
    {
        var manual = (StallMode)_manualStall;
        if (manual != StallMode.None)
        {
            return manual;
        }

        return StallAfterNWrites is { } n && Interlocked.Read(ref _writeCalls) >= n ? StallKind : StallMode.None;
    }
}
