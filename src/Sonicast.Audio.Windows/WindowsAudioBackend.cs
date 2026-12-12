using System.Runtime.Versioning;
using Sonicast.Core.Audio;
using Sonicast.Core.Endpoints;
using Sonicast.Core.Rendering;

namespace Sonicast.Audio.Windows;

/// <summary>Composes the Windows audio adapters without opening any devices.</summary>
public sealed class WindowsAudioBackend
{
    /// <summary>Minimum Windows build for process-loopback capture.</summary>
    public const int ProcessLoopbackMinimumBuild = 20348;

    private static readonly Version ProcessLoopbackMinimumVersion = new(10, 0, ProcessLoopbackMinimumBuild);

    /// <summary>Whether the current OS supports process loopback.</summary>
    public bool ProcessLoopbackSupported => IsProcessLoopbackSupported;

    /// <summary>Enumerates Windows render endpoints.</summary>
    public WasapiEndpointCatalog Endpoints { get; } = new();

    /// <summary>Subscribes to render endpoint changes. The caller owns the subscription.</summary>
    public IEndpointEvents WatchEndpoints() => new WasapiEndpointEvents();

    /// <summary>Opens an active endpoint's system volume control, or returns null. The caller owns the result.</summary>
    public IEndpointVolume? OpenEndpointVolume(string endpointId) => WasapiEndpointVolume.TryOpen(endpointId);

    /// <summary>Reads the native playback endpoints. A failed query must leave the current mute state intact.</summary>
    public bool TryGetNativeRenderEndpointIds(out IReadOnlyList<string> ids) =>
        WasapiEndpointCatalog.TryGetNativeRenderEndpointIds(out ids);

    /// <summary>Creates an unopened renderer for one endpoint.</summary>
    public IRenderSink CreateRenderSink(EndpointInfo endpoint) => new WasapiRenderSink(endpoint.Id, endpoint.FriendlyName);

    /// <summary>Creates an unopened renderer that opts in to the low-latency shared-mode path with silent fallback.</summary>
    public WasapiRenderSink CreateRenderSink(EndpointInfo endpoint, bool lowLatency) =>
        new(endpoint.Id, endpoint.FriendlyName, lowLatency);

    /// <summary>Reads shared-mode engine periods and compares buffer paths without starting a stream.</summary>
    public EnginePeriodProbeResult ProbeEnginePeriods(string endpointId) => EnginePeriodProbe.Probe(endpointId);

    /// <summary>Creates an unopened application-loopback source for one process tree.</summary>
    public ApplicationLoopbackSource CreateApplicationLoopback(uint processId) => new(processId);

    /// <summary>Creates an unopened endpoint loopback source.</summary>
    public IAudioSource CreateEndpointLoopback(EndpointInfo endpoint) => new EndpointLoopbackSource(endpoint.Id, endpoint.FriendlyName);

    /// <summary>Creates an unopened process-loopback source. Initialization checks OS support before opening audio.</summary>
    public ProcessLoopbackSource CreateProcessLoopback() => new();

    /// <summary>Probes a render endpoint without starting playback.</summary>
    public IReadOnlyList<FormatProbeResult> ProbeFormats(string endpointId, IReadOnlyList<int> sampleRates) =>
        FormatProbe.Probe(endpointId, sampleRates);

    [SupportedOSPlatformGuard("windows10.0.20348")]
    internal static bool IsProcessLoopbackSupported =>
        SupportsProcessLoopback(OperatingSystem.IsWindows() ? Environment.OSVersion.Version : null);

    internal static bool SupportsProcessLoopback(Version? windowsVersion) => windowsVersion >= ProcessLoopbackMinimumVersion;
}
