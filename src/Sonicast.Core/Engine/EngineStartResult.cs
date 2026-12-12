namespace Sonicast.Core.Engine;

/// <summary>Outcome of <see cref="SonicastEngine.Start"/>.</summary>
public enum EngineStartResult
{
    /// <summary>Capture and at least one pipeline are running.</summary>
    Started,
    /// <summary>The audio source could not be initialized or started.</summary>
    CaptureFailed,
    /// <summary>No target endpoint could be initialized or have a render thread launched.</summary>
    NoUsableEndpoint,
}
