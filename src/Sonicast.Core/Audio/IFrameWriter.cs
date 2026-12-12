namespace Sonicast.Core.Audio;

/// <summary>
/// Receives interleaved float32 samples from exactly one producer thread.
/// Implemented by the broadcast ring buffer.
/// </summary>
public interface IFrameWriter
{
    /// <summary>Interleaved channel count the writer expects.</summary>
    int Channels { get; }

    /// <summary>
    /// Writes whole frames. <paramref name="interleaved"/> length must be a multiple of <see cref="Channels"/>.
    /// Never blocks. Called only from the single producer thread.
    /// </summary>
    void Write(ReadOnlySpan<float> interleaved);
}
