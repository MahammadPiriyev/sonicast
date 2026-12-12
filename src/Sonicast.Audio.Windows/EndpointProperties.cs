using System.Diagnostics.CodeAnalysis;
using NAudio.CoreAudioApi;
using Sonicast.Core.Endpoints;

namespace Sonicast.Audio.Windows;

/// <summary>
/// Reads OS-provided endpoint properties and derives the (optional) transport classification.
/// Transport evidence is limited to values actually read from the OS; friendly names are never used.
/// </summary>
internal static class EndpointProperties
{
    // PKEY_Device_ContainerId {8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c},2
    private static readonly PropertyKey ContainerIdKey = new(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);

    // PKEY_Device_EnumeratorName {a45c254e-df1c-4efd-8020-67d146a850e0},24: enumerator of the endpoint's
    // parent device (e.g. USB, BTHENUM, HDAUDIO). Verified readable on endpoint property stores.
    private static readonly PropertyKey EnumeratorNameKey = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 24);

    private const uint FormFactorDigitalAudioDisplayDevice = 9;

    /// <summary>Maps EndpointFormFactor (mmdeviceapi.h) values to names.</summary>
    public static string FormFactorName(uint value) => value switch
    {
        0 => "RemoteNetworkDevice",
        1 => "Speakers",
        2 => "LineLevel",
        3 => "Headphones",
        4 => "Microphone",
        5 => "Headset",
        6 => "Handset",
        7 => "UnknownDigitalPassthrough",
        8 => "SPDIF",
        9 => "DigitalAudioDisplayDevice",
        10 => "UnknownFormFactor",
        _ => $"Unrecognized({value})",
    };

    /// <summary>Reads PKEY_AudioEndpoint_FormFactor; null when unavailable.</summary>
    public static uint? ReadFormFactor(MMDevice device) =>
        TryRead<uint>(device, PropertyKeys.PKEY_AudioEndpoint_FormFactor, out var v) ? v : null;

    /// <summary>Reads PKEY_Device_ContainerId; null when unavailable.</summary>
    public static Guid? ReadContainerId(MMDevice device) =>
        TryRead<Guid>(device, ContainerIdKey, out var v) ? v : null;

    /// <summary>Reads PKEY_Device_EnumeratorName; null when unavailable.</summary>
    public static string? ReadEnumeratorName(MMDevice device) =>
        TryRead<string>(device, EnumeratorNameKey, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;

    /// <summary>
    /// Derives transport and evidence from the form factor and the parent device enumerator.
    /// Anything not clearly identifiable stays <see cref="EndpointTransport.Unknown"/> (the evidence text
    /// still records what was read).
    /// </summary>
    public static (EndpointTransport Transport, string? Evidence) InferTransport(uint? formFactor, string? enumerator)
    {
        if (formFactor == FormFactorDigitalAudioDisplayDevice)
        {
            return (EndpointTransport.DigitalDisplay, "formFactor=DigitalAudioDisplayDevice");
        }

        if (enumerator is null)
        {
            return (EndpointTransport.Unknown, null);
        }

        var evidence = $"enumerator={enumerator}";
        if (enumerator.Equals("USB", StringComparison.OrdinalIgnoreCase))
        {
            return (EndpointTransport.Usb, evidence);
        }

        // BTHENUM (A2DP/HFP), BTHHFENUM (hands-free), BTHLE / BTHLEDEVICE (LE).
        if (enumerator.StartsWith("BTH", StringComparison.OrdinalIgnoreCase))
        {
            return (EndpointTransport.Bluetooth, evidence);
        }

        if (enumerator.Equals("HDAUDIO", StringComparison.OrdinalIgnoreCase))
        {
            return (EndpointTransport.Internal, evidence);
        }

        if (enumerator.Equals("SWD", StringComparison.OrdinalIgnoreCase)
            || enumerator.Equals("ROOT", StringComparison.OrdinalIgnoreCase))
        {
            return (EndpointTransport.Virtual, evidence);
        }

        return (EndpointTransport.Unknown, evidence);
    }

    private static bool TryRead<T>(MMDevice device, PropertyKey key, [MaybeNullWhen(false)] out T value)
    {
        value = default!;
        try
        {
            var store = device.Properties;
            return store.Contains(key) && store.TryGetValue(key, out value);
        }
        catch (Exception)
        {
            // Property stores of removed/odd endpoints can throw; the field is optional.
            return false;
        }
    }
}
