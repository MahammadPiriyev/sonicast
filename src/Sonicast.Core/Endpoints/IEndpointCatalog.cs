namespace Sonicast.Core.Endpoints;

/// <summary>Enumerates Windows render endpoints. Implemented over WASAPI/MMDevice; faked in tests.</summary>
public interface IEndpointCatalog
{
    /// <summary>
    /// Returns render endpoints in a stable order (active first, then by name, then by ID).
    /// When <paramref name="includeInactive"/> is false, only active endpoints are returned.
    /// </summary>
    IReadOnlyList<EndpointInfo> GetRenderEndpoints(bool includeInactive);
}
