using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Sonicast.Core.Audio;
using Sonicast.Core.Rendering;

namespace Sonicast.Audio.Windows;

/// <summary>
/// Shared-mode, event-driven WASAPI render client for one endpoint (<see cref="IRenderSink"/>), built on NAudio
/// 3.3.0 <c>AudioClient</c>/<c>AudioRenderClient</c>/<c>AudioClockClient</c>. Stream flags are
/// AUTOCONVERTPCM | SRC_DEFAULT_QUALITY | EVENTCALLBACK; the stream category is never set (default, never
/// Communications). Initialize does not start playback; <see cref="Start"/> does (audible).
/// <para>
/// Ownership: the sink owns the enumerator, device, audio client (and its render/clock wrappers) and the event
/// handle, and releases them in <see cref="Dispose"/>. Dispose is idempotent and safe after a partial Initialize.
/// Pipeline-thread methods surface device errors (e.g. AUDCLNT_E_DEVICE_INVALIDATED) as exceptions; the caller
/// isolates them. Pipeline-thread methods do not allocate.
/// </para>
/// </summary>
public sealed class WasapiRenderSink : IRenderSink
{
    private const long RequestedBufferHns = 250_000; // 25 ms; shared-mode engine period may enlarge it.

    private readonly object _lifecycleGate = new();
    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _device;
    private AudioClient? _client;
    private AudioRenderClient? _render;
    private AudioClockClient? _clock;
    private EventWaitHandle? _event;
    private int _channels;
    private int _blockAlign;
    private int _sampleRate;
    private ulong _clockFrequency;
    private IntPtr _mmcssHandle;
    private bool _started;
    private bool _disposed;

    /// <summary>Creates an uninitialised sink for the exact endpoint ID.</summary>
    public WasapiRenderSink(string endpointId, string displayName)
        : this(endpointId, displayName, lowLatency: false)
    {
    }

    /// <summary>
    /// Creates an uninitialised sink. With <paramref name="lowLatency"/> the sink first tries IAudioClient3
    /// InitializeSharedAudioStream at this endpoint's smallest supported engine period and silently falls back to the
    /// regular path on any failure (see <see cref="LowLatencyFallbackReason"/>).
    /// </summary>
    public WasapiRenderSink(string endpointId, string displayName, bool lowLatency)
    {
        ArgumentException.ThrowIfNullOrEmpty(endpointId);
        EndpointId = endpointId;
        DisplayName = displayName ?? string.Empty;
        LowLatencyRequested = lowLatency;
    }

    /// <summary>Whether the low-latency path was requested for this sink.</summary>
    public bool LowLatencyRequested { get; }

    /// <summary>True when the stream was initialised with IAudioClient3 at a reduced engine period.</summary>
    public bool LowLatencyActive { get; private set; }

    /// <summary>Why a requested low-latency path was not used (no device identifiers), or null.</summary>
    public string? LowLatencyFallbackReason { get; private set; }

    /// <inheritdoc />
    public double? DevicePeriodMilliseconds { get; private set; }

    /// <inheritdoc />
    public string EndpointId { get; }

    /// <inheritdoc />
    public string DisplayName { get; }

    /// <inheritdoc />
    public AudioFormat Format { get; private set; }

    /// <inheritdoc />
    public int BufferFrames { get; private set; }

    /// <inheritdoc />
    public double? StreamLatencyMilliseconds { get; private set; }

    /// <inheritdoc />
    public void Initialize(int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(sampleRate, 0);
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_client is not null)
            {
                throw new InvalidOperationException("Sink is already initialized.");
            }

            try
            {
                _enumerator = new MMDeviceEnumerator();
                _device = _enumerator.GetDevice(EndpointId);
                if (_device.DataFlow != DataFlow.Render)
                {
                    throw new InvalidOperationException("Endpoint is not a render endpoint.");
                }

                if (_device.State != DeviceState.Active)
                {
                    throw new InvalidOperationException($"Endpoint is not active (state {_device.State}).");
                }

                _client = _device.CreateAudioClient();
                var mixWave = _client.MixFormat;
                var mix = WasapiFormats.ToAudioFormat(mixWave);
                var wave = WasapiFormats.CreateFloat32(sampleRate, mix.Channels, mix.ChannelMask);
                var mask = ((WaveFormatExtensible)wave).ChannelMask;

                var lowLatencyDone = false;
                if (LowLatencyRequested)
                {
                    lowLatencyDone = TryInitializeLowLatency(mixWave, mix, sampleRate);
                    if (!lowLatencyDone)
                    {
                        // A failed initialise invalidates the client: use a fresh one for the regular path.
                        SafeDispose(_client);
                        _client = _device.CreateAudioClient();
                    }
                }

                if (!lowLatencyDone)
                {
                    _client.Initialize(
                        AudioClientShareMode.Shared,
                        AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality | AudioClientStreamFlags.EventCallback,
                        RequestedBufferHns,
                        0,
                        wave,
                        Guid.Empty);
                }

                _event = new EventWaitHandle(false, EventResetMode.AutoReset);
                _client.SetEventHandle(_event.SafeWaitHandle.DangerousGetHandle());

                _channels = mix.Channels;
                _sampleRate = sampleRate;
                _blockAlign = wave.BlockAlign;
                BufferFrames = _client.BufferSize;
                DevicePeriodMilliseconds ??= TryReadRegularPeriod(_client);
                Format = AudioFormat.Float32(sampleRate, mix.Channels) with { ChannelMask = mask };
                StreamLatencyMilliseconds = ReadLatency(_client);
                _render = _client.AudioRenderClient;
                _clock = _client.AudioClockClient;
                _clockFrequency = _clock.Frequency;
            }
            catch
            {
                ReleaseAll();
                throw;
            }
        }
    }

    /// <inheritdoc />
    public bool PrepareRenderThread()
    {
        if (_mmcssHandle == IntPtr.Zero)
        {
            _mmcssHandle = Mmcss.TryRegister("Audio", out _);
        }

        return _mmcssHandle != IntPtr.Zero;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Audible from here on. The pipeline should write an initial buffer (silence or data) before calling this to
    /// avoid an immediate underrun.
    /// </remarks>
    public void Start()
    {
        var client = _client ?? throw new InvalidOperationException("Sink is not initialized.");
        client.Start();
        _started = true;
    }

    /// <inheritdoc />
    public void Stop()
    {
        try
        {
            if (_started)
            {
                _started = false;
                _client?.Stop();
            }
        }
        catch (Exception)
        {
            // Idempotent and non-throwing by contract (device may already be invalidated).
        }
        finally
        {
            // Stop runs on the same pipeline thread that registered, including after prefill failure.
            Mmcss.Revert(_mmcssHandle);
            _mmcssHandle = IntPtr.Zero;
        }
    }

    /// <inheritdoc />
    public bool WaitForBufferRequest(int timeoutMilliseconds)
    {
        var evt = _event ?? throw new InvalidOperationException("Sink is not initialized.");
        return evt.WaitOne(timeoutMilliseconds);
    }

    /// <inheritdoc />
    public int GetWritableFrames()
    {
        var client = _client ?? throw new InvalidOperationException("Sink is not initialized.");
        return BufferFrames - client.CurrentPadding;
    }

    /// <inheritdoc />
    public int GetPaddingFrames()
    {
        var client = _client ?? throw new InvalidOperationException("Sink is not initialized.");
        return client.CurrentPadding;
    }

    /// <inheritdoc />
    public void Write(ReadOnlySpan<float> interleaved)
    {
        var render = _render ?? throw new InvalidOperationException("Sink is not initialized.");
        var frames = interleaved.Length / _channels;
        if (frames == 0)
        {
            return;
        }

        // The lease is a struct (no heap allocation). Release(frames) must be called explicitly: NAudio 3.3.0's
        // RenderBufferLease.Dispose releases ZERO frames (discards the packet) when Release was never called.
        using var lease = render.GetBufferLease(frames, _blockAlign);
        interleaved[..(frames * _channels)].CopyTo(MemoryMarshal.Cast<byte, float>(lease.Buffer));
        lease.Release(frames, AudioClientBufferFlags.None);
    }

    /// <inheritdoc />
    /// <remarks>
    /// IAudioClock::GetPosition returns the device position in units of IAudioClock::GetFrequency and a QPC value
    /// in 100-ns units; position is converted to frames of <see cref="Format"/> and QPC to Stopwatch ticks.
    /// A false result from the clock (position valid but QPC unreliable, S_FALSE) is reported as false.
    /// </remarks>
    public bool TryGetTiming(out RenderTiming timing)
    {
        timing = default;
        var clock = _clock;
        if (clock is null || _clockFrequency == 0)
        {
            return false;
        }

        if (!clock.GetPosition(out var position, out var qpc))
        {
            return false;
        }

        return TryConvertClockObservation(position, _clockFrequency, _sampleRate, qpc, out timing);
    }

    internal static bool TryConvertClockObservation(
        ulong position, ulong clockFrequency, int sampleRate, ulong qpc100Nanoseconds, out RenderTiming timing)
    {
        timing = default;
        if (clockFrequency == 0 || sampleRate <= 0 || qpc100Nanoseconds == 0)
        {
            return false;
        }

        // The device and host clocks have separate units. Do not substitute a new host timestamp:
        // GetPosition paired this position with the QPC time at which it was observed.
        var frames = (UInt128)position * (uint)sampleRate / clockFrequency;
        var ticks = (UInt128)qpc100Nanoseconds * (ulong)Stopwatch.Frequency / 10_000_000u;
        if (frames > long.MaxValue || ticks == 0 || ticks > long.MaxValue)
        {
            return false;
        }

        timing = new RenderTiming((long)frames, (long)ticks);
        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_lifecycleGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Stop();
            ReleaseAll();
        }
    }

    /// <summary>
    /// IAudioClient3 shared streams accept only the engine mix format and EVENTCALLBACK (no conversion), so the path is
    /// eligible only when the requested float32 format equals the mix format. Returns false (client invalid) on any
    /// failure; nothing is thrown to the caller.
    /// </summary>
    private bool TryInitializeLowLatency(WaveFormat mixWave, AudioFormat mix, int sampleRate)
    {
        var client = _client!;
        if (!client.SupportsAudioClient3)
        {
            LowLatencyFallbackReason = "IAudioClient3 is not available";
            return false;
        }

        if (!mix.IsFloat32 || mix.SampleRate != sampleRate)
        {
            LowLatencyFallbackReason = "the engine mix format is not float32 at the capture sample rate";
            return false;
        }

        try
        {
            var periods = client.GetSharedModeEnginePeriod(mixWave);
            if (EnginePeriodProbe.ChooseLowLatencyPeriod(
                    periods.FundamentalPeriodInFrames, periods.MinPeriodInFrames, periods.MaxPeriodInFrames, sampleRate) is not { } period)
            {
                LowLatencyFallbackReason = "no legal engine period at or above the safety floor";
                return false;
            }

            // The period applies to the whole endpoint while this stream is open; a refusal (for example because the
            // periodicity is locked by another client) is an expected fallback, not a fault.
            client.InitializeSharedAudioStream(AudioClientStreamFlags.EventCallback, period, mixWave, Guid.Empty);
            LowLatencyActive = true;
            DevicePeriodMilliseconds = EnginePeriodProbe.FramesToMilliseconds(period, sampleRate);
            return true;
        }
        catch (Exception ex)
        {
            LowLatencyFallbackReason = $"{ex.GetType().Name} 0x{ex.HResult:X8}";
            return false;
        }
    }

    private static double? TryReadRegularPeriod(AudioClient client)
    {
        try
        {
            return WasapiFormats.HnsToMilliseconds(client.DefaultDevicePeriod);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static double? ReadLatency(AudioClient client)
    {
        try
        {
            return WasapiFormats.HnsToMilliseconds(client.StreamLatency);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void ReleaseAll()
    {
        // Reverse order of creation; each step is isolated so one failure cannot leak the rest.
        _started = false;
        SafeDispose(_clock);
        SafeDispose(_render);
        SafeDispose(_client);
        SafeDispose(_event);
        SafeDispose(_device);
        SafeDispose(_enumerator);
        _clock = null;
        _render = null;
        _client = null;
        _event = null;
        _device = null;
        _enumerator = null;
    }

    private static void SafeDispose(IDisposable? disposable)
    {
        try
        {
            disposable?.Dispose();
        }
        catch (Exception)
        {
            // Teardown must not throw.
        }
    }
}
