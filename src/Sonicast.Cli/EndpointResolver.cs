using Sonicast.Core.Endpoints;

namespace Sonicast.Cli;

/// <summary>Resolves endpoint tokens using one catalog snapshot so indices match what 'list' printed.</summary>
internal sealed class EndpointResolver
{
    public EndpointResolver(IEndpointCatalog catalog)
    {
        All = catalog.GetRenderEndpoints(includeInactive: true);
        var active = new List<EndpointInfo>();
        foreach (var e in All)
        {
            if (e.State == EndpointState.Active)
            {
                active.Add(e);
            }
        }

        Active = active;
    }

    public IReadOnlyList<EndpointInfo> All { get; }

    public IReadOnlyList<EndpointInfo> Active { get; }

    public bool TryResolve(string token, out EndpointInfo endpoint, out string error)
    {
        endpoint = null!;
        if (!EndpointSelector.TryResolve(token, Active, All, out var id, out error))
        {
            return false;
        }

        foreach (var e in All)
        {
            if (e.Id == id)
            {
                endpoint = e;
                return true;
            }
        }

        error = $"Endpoint '{token}' disappeared during resolution.";
        return false;
    }
}
