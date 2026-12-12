using Sonicast.Core.Audio;

namespace Sonicast.Core.Endpoints;

/// <summary>
/// Snapshot of one Windows render endpoint. The exact <see cref="Id"/> is the only routing key;
/// friendly names may be duplicated.
/// </summary>
public sealed record EndpointInfo
{
    /// <summary>OS-provided MMDevice endpoint ID (exact, canonical).</summary>
    public required string Id { get; init; }

    /// <summary>OS-provided friendly name (may be duplicated).</summary>
    public required string FriendlyName { get; init; }

    /// <summary>OS-provided device state.</summary>
    public required EndpointState State { get; init; }

    /// <summary>OS-provided: default render endpoint for the Console role.</summary>
    public bool IsDefaultConsole { get; init; }

    /// <summary>OS-provided: default render endpoint for the Multimedia role.</summary>
    public bool IsDefaultMultimedia { get; init; }

    /// <summary>OS-provided: default render endpoint for the Communications role.</summary>
    public bool IsDefaultCommunications { get; init; }

    /// <summary>OS-provided shared-mode mix format; null when unavailable (e.g. inactive endpoint).</summary>
    public AudioFormat? MixFormat { get; init; }

    /// <summary>OS-provided form factor name (PKEY_AudioEndpoint_FormFactor), or null.</summary>
    public string? FormFactor { get; init; }

    /// <summary>OS-provided container ID grouping endpoints of one physical device, or null.</summary>
    public Guid? ContainerId { get; init; }

    /// <summary>Inferred transport; <see cref="EndpointTransport.Unknown"/> when not reliable.</summary>
    public EndpointTransport Transport { get; init; } = EndpointTransport.Unknown;

    /// <summary>What evidence the transport inference used (e.g. "enumerator=BTHENUM"), or null.</summary>
    public string? TransportEvidence { get; init; }

    /// <summary>True for the Windows default render endpoint of the Console or Multimedia role (D-010 "native").</summary>
    public bool IsNative => IsDefaultConsole || IsDefaultMultimedia;
}
