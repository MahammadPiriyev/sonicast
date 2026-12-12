namespace Sonicast.Core.Rendering;

/// <summary>Lifecycle state of one endpoint pipeline (Phase 02 subset of the DEVICE-LIFECYCLE state machine).</summary>
public enum PipelineState
{
    /// <summary>Constructed, not yet initialized.</summary>
    Created,
    /// <summary>Device opened; not yet rendering.</summary>
    Ready,
    /// <summary>Rendering.</summary>
    Running,
    /// <summary>Rendering silence because the endpoint became the native (default) endpoint (D-010).</summary>
    MutedNative,
    /// <summary>Initialization failed; this endpoint never started. Other endpoints are unaffected.</summary>
    Failed,
    /// <summary>Stopped by an error while running (e.g. device invalidated). Other endpoints are unaffected.</summary>
    Faulted,
    /// <summary>Stopped cleanly.</summary>
    Stopped,
}
