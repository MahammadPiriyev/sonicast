namespace Sonicast.Core.Endpoints;

/// <summary>
/// Endpoint lifecycle notifications. Handlers must return quickly and marshal work off the backend callback thread.
/// </summary>
public interface IEndpointEvents : IDisposable
{
    /// <summary>
    /// A default affecting native playback changed. Argument: new endpoint ID, or null when no default exists.
    /// </summary>
    event Action<string?>? DefaultRenderEndpointChanged;

    /// <summary>A new render endpoint was registered. Refresh the catalog to read its state.</summary>
    event Action<string>? EndpointAdded;

    /// <summary>A render endpoint changed state, or was removed (reported as <see cref="EndpointState.NotPresent"/>).</summary>
    event Action<string, EndpointState>? EndpointStateChanged;
}
