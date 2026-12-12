using Sonicast.Core.Endpoints;

namespace Sonicast.Core.Routing;

/// <summary>A routing request with endpoint references already resolved to exact IDs.</summary>
/// <param name="Source">Source mode.</param>
/// <param name="SourceEndpointId">Captured endpoint ID for <see cref="SourceKind.EndpointLoopback"/>; otherwise null.</param>
/// <param name="TargetIds">Target endpoint IDs, in user order. Any count ≥ 1; there is no upper limit.</param>
/// <param name="AllowNative">Opt-in to render to the native (default) endpoint under process loopback.</param>
/// <param name="Endpoints">Endpoint snapshot used for validation (include inactive endpoints for clear errors).</param>
public sealed record RoutingRequest(
    SourceKind Source,
    string? SourceEndpointId,
    IReadOnlyList<string> TargetIds,
    bool AllowNative,
    IReadOnlyList<EndpointInfo> Endpoints);
