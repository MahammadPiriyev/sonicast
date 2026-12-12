using Sonicast.Core.Audio;

namespace Sonicast.Core.Rendering;

/// <summary>
/// One output endpoint's render client. Driven by exactly one pipeline thread after <see cref="Initialize"/>.
/// Implemented by the WASAPI shared-mode sink; faked in tests. Methods other than
/// <see cref="Initialize"/> and <see cref="IDisposable.Dispose"/> are called only from the pipeline thread
/// and must not allocate.
/// </summary>
public interface IRenderSink : IDisposable
{
    /// <summary>Exact endpoint ID this sink renders to.</summary>
    string EndpointId { get; }

    /// <summary>Display name for diagnostics.</summary>
    string DisplayName { get; }

    /// <summary>
    /// Format the pipeline must write: float32 interleaved, at the requested sample rate,
    /// with the endpoint's channel count/mask. Valid after <see cref="Initialize"/>.
    /// </summary>
    AudioFormat Format { get; }

    /// <summary>Total frames of the sink's buffer. Valid after <see cref="Initialize"/>.</summary>
    int BufferFrames { get; }

    /// <summary>
    /// Opens the endpoint in shared mode for float32 at <paramref name="sampleRate"/>. Does not start playback.
    /// Throws on failure; the caller isolates the failure to this endpoint.
    /// </summary>
    void Initialize(int sampleRate);

    /// <summary>Starts the device stream (audible from here on).</summary>
    void Start();

    /// <summary>Stops the device stream. Idempotent; must not throw.</summary>
    void Stop();

    /// <summary>
    /// Waits for the device to request data (event-driven). Returns false on timeout.
    /// </summary>
    bool WaitForBufferRequest(int timeoutMilliseconds);

    /// <summary>Frames that can be written now (buffer size minus padding).</summary>
    int GetWritableFrames();

    /// <summary>Frames queued in the device buffer (padding).</summary>
    int GetPaddingFrames();

    /// <summary>
    /// Writes exactly <c>interleaved.Length / Format.Channels</c> frames (must be ≤ writable frames).
    /// </summary>
    void Write(ReadOnlySpan<float> interleaved);

    /// <summary>Samples the device clock; returns false when unsupported.</summary>
    bool TryGetTiming(out RenderTiming timing);

    /// <summary>OS-reported stream latency in milliseconds (Estimated), or null when unavailable.</summary>
    double? StreamLatencyMilliseconds { get; }
}
