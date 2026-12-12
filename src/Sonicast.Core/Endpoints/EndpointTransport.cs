namespace Sonicast.Core.Endpoints;

/// <summary>
/// Inferred transport classification. Always optional: <see cref="Unknown"/> endpoints are fully routable.
/// Never inferred from friendly names alone.
/// </summary>
public enum EndpointTransport
{
    /// <summary>No reliable classification available.</summary>
    Unknown,
    /// <summary>Bluetooth (from the device enumerator / instance path).</summary>
    Bluetooth,
    /// <summary>USB audio class device.</summary>
    Usb,
    /// <summary>HDMI or DisplayPort (from the form factor).</summary>
    DigitalDisplay,
    /// <summary>Internal / onboard device (e.g. HD Audio).</summary>
    Internal,
    /// <summary>Software or virtual device.</summary>
    Virtual,
}
