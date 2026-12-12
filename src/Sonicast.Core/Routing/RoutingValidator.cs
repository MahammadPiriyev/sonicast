using Sonicast.Core.Endpoints;

namespace Sonicast.Core.Routing;

/// <summary>
/// Feedback-prevention and configuration rules (FEEDBACK-PREVENTION R1, R3, R4, R5, R8; D-010).
/// Pure functions over an endpoint snapshot, so every rule is unit-testable.
/// </summary>
public static class RoutingValidator
{
    /// <summary>Validates a routing request before any audio starts.</summary>
    public static RoutingDecision Validate(RoutingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new List<string>();
        var warnings = new List<string>();
        var targets = new List<EndpointInfo>();

        var byId = new Dictionary<string, EndpointInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var endpoint in request.Endpoints)
        {
            byId.TryAdd(endpoint.Id, endpoint);
        }

        EndpointInfo? source = null;
        if (request.Source == SourceKind.EndpointLoopback)
        {
            if (string.IsNullOrWhiteSpace(request.SourceEndpointId))
            {
                errors.Add("Endpoint loopback requires a source endpoint.");
            }
            else if (!byId.TryGetValue(request.SourceEndpointId, out source))
            {
                errors.Add($"Source endpoint '{request.SourceEndpointId}' was not found.");
            }
            else if (source.State != EndpointState.Active)
            {
                errors.Add($"Source endpoint '{source.FriendlyName}' is not active ({source.State}).");
            }
        }
        else if (request.SourceEndpointId is not null)
        {
            errors.Add("A source endpoint is only valid for endpoint loopback.");
        }

        if (request.TargetIds.Count == 0)
        {
            errors.Add("At least one target endpoint is required.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in request.TargetIds)
        {
            if (!seen.Add(id))
            {
                errors.Add($"Duplicate target endpoint '{Describe(id, byId)}'. Each endpoint may be selected once.");
                continue;
            }

            if (!byId.TryGetValue(id, out var target))
            {
                errors.Add($"Target endpoint '{id}' was not found.");
                continue;
            }

            if (target.State != EndpointState.Active)
            {
                errors.Add($"Target '{target.FriendlyName}' is not active ({target.State}).");
                continue;
            }

            // R1: hard block, no option can override it.
            if (source is not null && string.Equals(source.Id, target.Id, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"R1: '{target.FriendlyName}' is the captured endpoint and can never be a render target (recursive feedback).");
                continue;
            }

            // R3 / D-010: native endpoint under process loopback.
            if (UsesNativeProtection(request.Source) && target.IsNative)
            {
                if (request.AllowNative)
                {
                    warnings.Add($"R3: '{target.FriendlyName}' is a native output. Applications already play there natively, " +
                                 "so audio will be DUPLICATED (heard twice, offset) on this endpoint (--allow-native).");
                }
                else
                {
                    errors.Add($"R3: '{target.FriendlyName}' is a native output; applications already play there natively. " +
                               "Choose a different default output, or pass --allow-native to accept duplicated playback.");
                    continue;
                }
            }

            // R4: sibling endpoint of the captured endpoint (same physical device) — warning only.
            if (source?.DeviceGroupId is { } sourceGroup && target.DeviceGroupId == sourceGroup)
            {
                warnings.Add($"R4: '{target.FriendlyName}' belongs to the same physical device as the captured endpoint; check for echo.");
            }

            targets.Add(target);
        }

        return new RoutingDecision
        {
            Errors = errors,
            Warnings = warnings,
            Targets = errors.Count == 0 ? targets : [],
            SourceEndpoint = source,
        };
    }

    /// <summary>
    /// R5 runtime re-validation after a default-device change: returns true when the target must be muted because
    /// it became the native endpoint under process loopback without an explicit opt-in (D-010).
    /// </summary>
    public static bool MustMuteAfterDefaultChange(SourceKind source, string targetId, string? newDefaultId, bool allowNative)
    {
        return UsesNativeProtection(source) && !allowNative && newDefaultId is not null &&
               string.Equals(targetId, newDefaultId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Process-based capture (all other processes, or one application's tree) leaves the original playback on the
    /// native endpoint, so R3/R5 apply to both.
    /// </summary>
    private static bool UsesNativeProtection(SourceKind source) =>
        source is SourceKind.ProcessLoopback or SourceKind.ApplicationLoopback;

    private static string Describe(string id, Dictionary<string, EndpointInfo> byId) =>
        byId.TryGetValue(id, out var e) ? e.FriendlyName : id;
}
