namespace Sonicast.Core.Audio;

/// <summary>
/// A producer of canonical audio (interleaved float32). Implementations: test tone,
/// endpoint loopback, process loopback. Each source owns its producer thread.
/// </summary>
public interface IAudioSource : IDisposable
{
    /// <summary>Human-readable description (mode and parameters) for diagnostics.</summary>
    string Description { get; }

    /// <summary>
    /// Endpoint whose rendered mix is captured, available by the end of <see cref="Initialize"/>.
    /// Sources that do not capture a specific endpoint return null.
    /// </summary>
    string? CapturedEndpointId => null;

    /// <summary>
    /// Format delivered to the writer: always float32 interleaved. Valid after <see cref="Initialize"/>.
    /// </summary>
    AudioFormat Format { get; }

    /// <summary>
    /// Opens the underlying device/session and fixes <see cref="Format"/>. Throws on failure.
    /// Must not produce audio. Called once, on the control thread.
    /// </summary>
    void Initialize();

    /// <summary>
    /// Starts delivering frames to <paramref name="writer"/> from the source's own thread.
    /// </summary>
    void Start(IFrameWriter writer);

    /// <summary>Stops delivery and joins the producer thread. Idempotent.</summary>
    void Stop();

    /// <summary>After disposal, collects resources deferred by a producer that missed its stop deadline. Never waits.</summary>
    bool TryCompleteShutdown() => true;

    /// <summary>Frames delivered to the writer so far (thread-safe read).</summary>
    long FramesProduced { get; }

    /// <summary>
    /// Set when the producer stopped because of an error (thread-safe read); null otherwise.
    /// </summary>
    Exception? Fault { get; }
}
