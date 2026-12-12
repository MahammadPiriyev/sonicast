using Sonicast.Core.Rendering;

namespace Sonicast.Desktop.ViewModels;

internal sealed record DiagnosticRow(EndpointSnapshot Endpoint)
{
    public string Name => Endpoint.DisplayName;
    public string State => Endpoint.Synchronization is { } sync
        ? $"{Endpoint.State}  /  {sync.State}"
        : Endpoint.State.ToString();
    public string Presentation => Endpoint.PresentationLatencyMilliseconds is { } latency
        ? $"Known stages: {latency:0.0} ms (see evidence below)" : "Presentation latency unavailable";
    public string Delay => $"Applied software delay: {Endpoint.SyncAddedDelayMilliseconds:0.0} ms";
    public string Drift => Endpoint.EstimatedDriftPpm is { } drift
        ? $"Estimated clock drift: {drift:+0.0;-0.0;0.0} ppm" : "Estimated clock drift: unavailable";
    public string Buffers => $"Ring: {Endpoint.RingBufferedFrames:N0}/{Endpoint.TargetLatencyFrames:N0} target frames   " +
        $"Device: {Endpoint.DevicePaddingFrames:N0}/{Endpoint.BufferFrames:N0} frames";
    public string Glitches => $"Underruns: {Endpoint.Underruns:N0}   Overruns: {Endpoint.Overruns:N0}   Dropped frames: {Endpoint.DroppedFrames:N0}";
    public string LatencyStages => string.Join(Environment.NewLine, Endpoint.Latency.Select(stage =>
        stage.Milliseconds is { } value ? $"{stage.Stage}: {value:0.0} ms · {stage.Evidence}" : $"{stage.Stage}: unavailable"));
    public string? Error => Endpoint.Error;
}
