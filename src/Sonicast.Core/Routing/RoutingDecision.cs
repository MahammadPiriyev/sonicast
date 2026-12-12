using Sonicast.Core.Endpoints;

namespace Sonicast.Core.Routing;

/// <summary>Result of routing validation. Playback may start only when <see cref="IsValid"/> is true (rule R8).</summary>
public sealed record RoutingDecision
{
    /// <summary>Blocking problems. Non-empty means the configuration is rejected.</summary>
    public required IReadOnlyList<string> Errors { get; init; }

    /// <summary>Non-blocking warnings that must be shown to the user.</summary>
    public required IReadOnlyList<string> Warnings { get; init; }

    /// <summary>Validated targets in user order (empty when invalid).</summary>
    public required IReadOnlyList<EndpointInfo> Targets { get; init; }

    /// <summary>Captured endpoint for endpoint loopback; otherwise null.</summary>
    public EndpointInfo? SourceEndpoint { get; init; }

    /// <summary>True when there are no errors.</summary>
    public bool IsValid => Errors.Count == 0;
}
