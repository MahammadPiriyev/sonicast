using NAudio.CoreAudioApi;
using Sonicast.Core.Audio;

namespace Sonicast.Audio.Windows;

/// <summary>
/// Classic WASAPI endpoint loopback (AUDCLNT_STREAMFLAGS_LOOPBACK, shared mode) of one render endpoint at its mix
/// format, via NAudio 3.3.0 <c>AudioClient</c>/<c>AudioCaptureClient</c> (a custom event-driven loop instead of
/// <c>WasapiLoopbackCapture</c>, which allocates a byte[] per packet and raises events).
/// <para>
/// Silence: Windows delivers no packets while nothing plays on the endpoint; <see cref="IAudioSource.FramesProduced"/>
/// then stays constant and the writer receives nothing. Consumers must not assume continuous delivery.
/// Packets flagged AUDCLNT_BUFFERFLAGS_SILENT are written as zeros.
/// </para>
/// <para>The endpoint captured here must never be a render target (rule R1); validation is the caller's job.</para>
/// Ownership: owns the enumerator, device and capture loop (which owns the audio client); released in <see cref="Dispose"/>.
/// </summary>
public sealed class EndpointLoopbackSource : IAudioSource
{
    private const long BufferHns = 1_000_000; // 100 ms

    private readonly string _displayName;
    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _device;
    private WasapiCaptureLoop? _loop;
    private bool _disposed;

    /// <summary>Creates an uninitialised source for the exact endpoint ID.</summary>
    public EndpointLoopbackSource(string endpointId, string displayName)
    {
        ArgumentException.ThrowIfNullOrEmpty(endpointId);
        EndpointId = endpointId;
        _displayName = displayName ?? string.Empty;
    }

    /// <summary>Exact ID of the captured render endpoint.</summary>
    public string EndpointId { get; }

    /// <inheritdoc />
    public string CapturedEndpointId => EndpointId;

    /// <inheritdoc />
    public string Description => $"Endpoint loopback of '{_displayName}' (shared mode, mix format)";

    /// <inheritdoc />
    public AudioFormat Format { get; private set; }

    /// <summary>The endpoint's native (mix) capture format before conversion to float32.</summary>
    public AudioFormat NativeFormat { get; private set; }

    /// <inheritdoc />
    public long FramesProduced => _loop?.FramesProduced ?? 0;

    /// <inheritdoc />
    public Exception? Fault => _loop?.Fault;

    /// <inheritdoc />
    public void Initialize()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_loop is not null)
        {
            throw new InvalidOperationException("Source is already initialized.");
        }

        AudioClient? client = null;
        try
        {
            _enumerator = new MMDeviceEnumerator();
            _device = _enumerator.GetDevice(EndpointId);
            if (_device.DataFlow != DataFlow.Render)
            {
                throw new InvalidOperationException("Loopback requires a render endpoint.");
            }

            client = _device.CreateAudioClient();
            var mix = client.MixFormat;
            var native = WasapiFormats.ToAudioFormat(mix);
            if (!SampleConverter.IsSupported(native))
            {
                throw new NotSupportedException($"Unsupported endpoint mix format: {native}");
            }

            client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback, BufferHns, 0, mix, Guid.Empty);
            NativeFormat = native;
            Format = AudioFormat.Float32(native.SampleRate, native.Channels) with { ChannelMask = native.ChannelMask };
            _loop = new WasapiCaptureLoop(client, native, mix.BlockAlign, "Sonicast.EndpointLoopback");
            client = null; // Ownership moved to the loop.
        }
        catch
        {
            client?.Dispose();
            ReleaseDevice();
            throw;
        }
    }

    /// <inheritdoc />
    public void Start(IFrameWriter writer)
    {
        var loop = _loop ?? throw new InvalidOperationException("Source is not initialized.");
        loop.Start(writer);
    }

    /// <inheritdoc />
    public void Stop() => _loop?.Stop();

    /// <inheritdoc />
    public bool TryCompleteShutdown() => _loop?.TryCompleteShutdown() ?? true;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _loop?.Dispose();
        ReleaseDevice();
    }

    private void ReleaseDevice()
    {
        try
        {
            _device?.Dispose();
            _enumerator?.Dispose();
        }
        catch (Exception)
        {
            // Teardown must not throw.
        }

        _device = null;
        _enumerator = null;
    }
}
