using NAudio.CoreAudioApi;
using Sonicast.Core.Endpoints;

namespace Sonicast.Audio.Windows;

/// <summary>
/// <see cref="IEndpointEvents"/> over NAudio 3.3.0's <see cref="MMDeviceNotificationClient"/> (created with
/// <c>MMDeviceEnumerator.CreateNotificationClient(useSynchronizationContext: false)</c>; NAudio 3.x does not
/// expose the raw IMMNotificationClient interface). Events are raised on a Windows audio worker thread; handlers
/// here only translate arguments and never call Core Audio (NAudio documents a deadlock risk).
/// Ownership: this object owns the enumerator and the notification client; <see cref="Dispose"/> unsubscribes first.
/// </summary>
public sealed class WasapiEndpointEvents : IEndpointEvents
{
    // IMMNotificationClient state callbacks carry no data-flow. Core Audio endpoint IDs of capture devices start
    // with "{0.0.1.00000000}" and render devices with "{0.0.0.00000000}"; we only drop the capture prefix and
    // let anything else through (consumers only act on IDs they know).
    private const string CaptureIdPrefix = "{0.0.1.";

    private readonly MMDeviceEnumerator _enumerator;
    private readonly MMDeviceNotificationClient _client;
    private int _disposed;

    /// <summary>Registers for notifications immediately.</summary>
    public WasapiEndpointEvents()
    {
        _enumerator = new MMDeviceEnumerator();
        try
        {
            _client = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
        }
        catch
        {
            _enumerator.Dispose();
            throw;
        }

        _client.DeviceStateChanged += OnDeviceStateChanged;
        _client.DeviceAdded += OnDeviceAdded;
        _client.DeviceRemoved += OnDeviceRemoved;
        _client.DefaultDeviceChanged += OnDefaultDeviceChanged;
    }

    /// <inheritdoc />
    public event Action<string?>? DefaultRenderEndpointChanged;

    /// <inheritdoc />
    public event Action<string>? EndpointAdded;

    /// <inheritdoc />
    public event Action<string, EndpointState>? EndpointStateChanged;

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _client.DeviceStateChanged -= OnDeviceStateChanged;
        _client.DeviceAdded -= OnDeviceAdded;
        _client.DeviceRemoved -= OnDeviceRemoved;
        _client.DefaultDeviceChanged -= OnDefaultDeviceChanged;
        _client.Dispose();
        _enumerator.Dispose();
    }

    private static bool IsRenderId(string? id) =>
        !string.IsNullOrEmpty(id) && !id.StartsWith(CaptureIdPrefix, StringComparison.Ordinal);

    private void OnDeviceStateChanged(object? sender, DeviceStateChangedEventArgs e)
    {
        if (!IsRenderId(e.DeviceId))
        {
            return;
        }

        Raise(() => EndpointStateChanged?.Invoke(e.DeviceId, WasapiFormats.ToEndpointState(e.NewState)));
    }

    private void OnDeviceRemoved(object? sender, DeviceNotificationEventArgs e)
    {
        if (!IsRenderId(e.DeviceId))
        {
            return;
        }

        Raise(() => EndpointStateChanged?.Invoke(e.DeviceId, EndpointState.NotPresent));
    }

    private void OnDeviceAdded(object? sender, DeviceNotificationEventArgs e)
    {
        if (IsRenderId(e.DeviceId))
        {
            // The added callback has no state. Let the control thread read the catalog.
            Raise(() => EndpointAdded?.Invoke(e.DeviceId));
        }
    }

    private void OnDefaultDeviceChanged(object? sender, DefaultDeviceChangedEventArgs e)
    {
        if (e.Flow != DataFlow.Render || e.Role == Role.Communications)
        {
            return;
        }

        var id = string.IsNullOrEmpty(e.DeviceId) ? null : e.DeviceId;
        Raise(() => DefaultRenderEndpointChanged?.Invoke(id));
    }

    private static void Raise(Action raise)
    {
        try
        {
            raise();
        }
        catch (Exception)
        {
            // A throwing subscriber must not unwind into the Windows audio worker thread.
        }
    }
}
