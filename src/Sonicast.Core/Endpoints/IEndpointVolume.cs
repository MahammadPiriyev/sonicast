namespace Sonicast.Core.Endpoints;

/// <summary>
/// The operating system's own volume and mute control for one render endpoint, plus its playback peak meter.
/// This is separate from the software gain Sonicast applies to the audio it renders.
/// </summary>
public interface IEndpointVolume : IDisposable
{
    /// <summary>Current endpoint volume, 0 to 1.</summary>
    float Volume { get; }

    /// <summary>Current endpoint mute state.</summary>
    bool Muted { get; }

    /// <summary>
    /// The volume or mute state was changed by something other than this object (the system mixer, a hardware
    /// control or another application). Arguments: volume (0 to 1) and mute state. Raised on a backend thread.
    /// </summary>
    event Action<float, bool>? Changed;

    /// <summary>Sets the endpoint volume (0 to 1) without raising <see cref="Changed"/> for this object.</summary>
    void SetVolume(float volume);

    /// <summary>Sets the endpoint mute state without raising <see cref="Changed"/> for this object.</summary>
    void SetMuted(bool muted);

    /// <summary>Reads the endpoint's current playback peak, 0 to 1. Returns 0 when the meter is unavailable.</summary>
    float ReadPeak();
}
