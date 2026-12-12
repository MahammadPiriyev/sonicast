using Sonicast.Core.Audio;

namespace Sonicast.Core.Endpoints;

/// <summary>
/// Snapshot of one render endpoint. The backend's opaque <see cref="Id"/> is the routing key;
/// friendly names may be duplicated.
/// </summary>
public record EndpointInfo
{
    /// <summary>Canonical endpoint ID. IDs must remain distinct under ordinal case-insensitive comparison.</summary>
    public required string Id { get; init; }

    /// <summary>OS-provided friendly name (may be duplicated).</summary>
    public required string FriendlyName { get; init; }

    /// <summary>OS-provided device state.</summary>
    public required EndpointState State { get; init; }

    /// <summary>Backend-reported mix format, or null when unavailable.</summary>
    public AudioFormat? MixFormat { get; init; }

    /// <summary>Backend-provided group ID for endpoints known to share a device, or null.</summary>
    public string? DeviceGroupId { get; init; }

    /// <summary>Inferred transport; <see cref="EndpointTransport.Unknown"/> when not reliable.</summary>
    public EndpointTransport Transport { get; init; } = EndpointTransport.Unknown;

    /// <summary>What evidence the transport inference used (e.g. "enumerator=BTHENUM"), or null.</summary>
    public string? TransportEvidence { get; init; }

    /// <summary>True when the backend identifies this endpoint as a native playback path for mirror routing.</summary>
    public bool IsNative { get; init; }
}
