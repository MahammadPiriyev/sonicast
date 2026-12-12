namespace Sonicast.Core.Endpoints;

/// <summary>Device state as reported by Windows (DEVICE_STATE_*).</summary>
public enum EndpointState
{
    /// <summary>Active and usable.</summary>
    Active,
    /// <summary>Disabled by the user.</summary>
    Disabled,
    /// <summary>Hardware not present (e.g. Bluetooth device not connected).</summary>
    NotPresent,
    /// <summary>Jack unplugged.</summary>
    Unplugged,
    /// <summary>Unrecognized state value.</summary>
    Unknown,
}
