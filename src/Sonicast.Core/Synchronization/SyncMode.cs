namespace Sonicast.Core.Synchronization;

/// <summary>
/// Trade-off between end-to-end latency and inter-device alignment for synchronized sessions.
/// Only meaningful when <see cref="Engine.EngineOptions.Synchronize"/> is true.
/// </summary>
public enum SyncMode
{
    /// <summary>Align every managed endpoint to the slowest one (software estimate plus calibration).</summary>
    Synchronized,

    /// <summary>
    /// Keep end-to-end latency low: drift correction stays on, but automatic alignment offsets are capped
    /// so a slow endpoint cannot force a large delay onto the others. Manual calibration still applies.
    /// </summary>
    LowLatency,

    /// <summary>
    /// <see cref="Synchronized"/> plus a reported total presentation latency that a media player can use as an
    /// audio/video offset. Sonicast cannot delay an application's video by itself.
    /// </summary>
    VideoSync,
}
