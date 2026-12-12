using NAudio.CoreAudioApi;
using Sonicast.Core.Audio;
using Sonicast.Core.Endpoints;

namespace Sonicast.Audio.Windows;

/// <summary>
/// <see cref="IEndpointCatalog"/> over NAudio's <c>MMDeviceEnumerator</c> (IMMDeviceEnumerator).
/// Each call enumerates afresh and disposes every COM wrapper before returning (no wrapper escapes).
/// Mix format comes from <c>IAudioClient::GetMixFormat</c> (a client is created and disposed; never initialised).
/// </summary>
public sealed class WasapiEndpointCatalog : IEndpointCatalog
{
    /// <inheritdoc />
    IReadOnlyList<EndpointInfo> IEndpointCatalog.GetRenderEndpoints(bool includeInactive) =>
        GetRenderEndpoints(includeInactive);

    /// <summary>Returns the portable endpoint data together with Windows-specific diagnostic metadata.</summary>
    public IReadOnlyList<WindowsEndpointInfo> GetRenderEndpoints(bool includeInactive)
    {
        using var enumerator = new MMDeviceEnumerator();
        var defaultConsole = TryGetDefaultId(enumerator, Role.Console);
        var defaultMultimedia = TryGetDefaultId(enumerator, Role.Multimedia);
        var defaultComms = TryGetDefaultId(enumerator, Role.Communications);

        var state = includeInactive ? DeviceState.All : DeviceState.Active;
        var result = new List<WindowsEndpointInfo>();
        using (var collection = enumerator.EnumerateAudioEndPoints(DataFlow.Render, state))
        {
            for (var i = 0; i < collection.Count; i++)
            {
                using var device = collection[i];
                var info = Describe(device, defaultConsole, defaultMultimedia, defaultComms);
                if (info is not null)
                {
                    result.Add(info);
                }
            }
        }

        result.Sort(static (a, b) =>
        {
            var byState = (a.State == EndpointState.Active ? 0 : 1).CompareTo(b.State == EndpointState.Active ? 0 : 1);
            if (byState != 0)
            {
                return byState;
            }

            var byName = StringComparer.OrdinalIgnoreCase.Compare(a.FriendlyName, b.FriendlyName);
            return byName != 0 ? byName : StringComparer.Ordinal.Compare(a.Id, b.Id);
        });
        return result;
    }

    private static WindowsEndpointInfo? Describe(MMDevice device, string? defConsole, string? defMultimedia, string? defComms)
    {
        string id;
        try
        {
            id = device.ID;
        }
        catch (Exception)
        {
            return null; // Endpoint vanished during enumeration.
        }

        var state = WasapiFormats.ToEndpointState(SafeState(device));
        var formFactor = EndpointProperties.ReadFormFactor(device);
        var (transport, evidence) = EndpointProperties.InferTransport(formFactor, EndpointProperties.ReadEnumeratorName(device));

        return new WindowsEndpointInfo(
            string.Equals(id, defConsole, StringComparison.Ordinal),
            string.Equals(id, defMultimedia, StringComparison.Ordinal),
            string.Equals(id, defComms, StringComparison.Ordinal),
            EndpointProperties.ReadContainerId(device))
        {
            Id = id,
            FriendlyName = SafeFriendlyName(device),
            State = state,
            MixFormat = state == EndpointState.Active ? TryReadMixFormat(device) : null,
            FormFactor = formFactor is { } ff ? EndpointProperties.FormFactorName(ff) : null,
            Transport = transport,
            TransportEvidence = evidence,
        };
    }

    private static DeviceState SafeState(MMDevice device)
    {
        try
        {
            return device.State;
        }
        catch (Exception)
        {
            return DeviceState.NotPresent;
        }
    }

    private static string SafeFriendlyName(MMDevice device)
    {
        try
        {
            return device.FriendlyName;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static AudioFormat? TryReadMixFormat(MMDevice device)
    {
        try
        {
            using var client = device.CreateAudioClient();
            return WasapiFormats.ToAudioFormat(client.MixFormat);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads only the Console and Multimedia default render endpoint IDs (the D-010 "native" set). Returns false when
    /// the query itself failed, so callers can keep their previous state instead of treating a failure as
    /// "no native endpoint" (review L-B). A role without a default contributes nothing and is not a failure.
    /// </summary>
    public static bool TryGetNativeRenderEndpointIds(out IReadOnlyList<string> ids)
    {
        var result = new List<string>(2);
        ids = result;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var role in new[] { Role.Console, Role.Multimedia })
            {
                if (!enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, role, out var device) || device is null)
                {
                    continue;
                }

                using (device)
                {
                    var id = device.ID;
                    if (!result.Contains(id, StringComparer.OrdinalIgnoreCase))
                    {
                        result.Add(id);
                    }
                }
            }

            return true;
        }
        catch (Exception)
        {
            result.Clear();
            return false;
        }
    }

    /// <summary>Returns the default render endpoint ID for a role, or null when no default exists.</summary>
    private static string? TryGetDefaultId(MMDeviceEnumerator enumerator, Role role)
    {
        try
        {
            if (!enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, role, out var device) || device is null)
            {
                return null;
            }

            using (device)
            {
                return device.ID;
            }
        }
        catch (Exception)
        {
            return null; // E_NOTFOUND when no default exists.
        }
    }
}
