namespace Sonicast.Core.Endpoints;

/// <summary>
/// Endpoint lifecycle notifications (IMMNotificationClient). Events are raised on a COM/system thread:
/// handlers must return quickly and marshal work to the control thread. Never call Core Audio from a handler.
/// </summary>
public interface IEndpointEvents : IDisposable
{
    /// <summary>
    /// The default render endpoint for the Console or Multimedia role changed. Argument: new endpoint ID, or null
    /// when no default exists.
    /// </summary>
    event Action<string?>? DefaultRenderEndpointChanged;

    /// <summary>A render endpoint changed state, or was removed (reported as <see cref="EndpointState.NotPresent"/>).</summary>
    event Action<string, EndpointState>? EndpointStateChanged;
}
