namespace Sonicast.Core.Routing;

/// <summary>Audio source mode.</summary>
public enum SourceKind
{
    /// <summary>Internal generated test tone (no capture).</summary>
    Tone,
    /// <summary>Process loopback excluding Sonicast's own process tree (D-009 primary).</summary>
    ProcessLoopback,
    /// <summary>Loopback of one render endpoint, which can never be a target (D-009 fallback, rule R1).</summary>
    EndpointLoopback,

    /// <summary>Process loopback of one application's process tree only (INCLUDE mode).</summary>
    ApplicationLoopback,
}
