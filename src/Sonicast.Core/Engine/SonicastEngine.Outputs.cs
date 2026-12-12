using Sonicast.Core.Rendering;
using Sonicast.Core.Routing;
using Sonicast.Core.Synchronization;

namespace Sonicast.Core.Engine;

public sealed partial class SonicastEngine
{
    private readonly List<EndpointPipeline> _retiring = [];
    private HashSet<string> _nativeEndpointIds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a prior render thread for this ID is still closing. Control thread only.</summary>
    public bool IsOutputRetiring(string endpointId) => _retiring.Any(pipeline =>
        string.Equals(pipeline.EndpointId, endpointId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether the capture producer failed or was stopped. Zero outputs can still leave capture healthy.</summary>
    public bool CaptureUnavailable => _stopped || _source.Fault is not null;

    /// <summary>
    /// Takes ownership of a fresh sink and attempts to enter the existing capture timeline. Control thread only.
    /// On failure the new sink is closed and previously attached outputs retain their timing targets.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "The engine owns the attached pipeline; the finally block closes rejected pipelines and sinks.")]
    public bool TryAttachOutput(IRenderSink sink, OutputAttachment attachment, out string? error)
    {
        EndpointPipeline? pipeline = null;
        var attached = false;
        try
        {
            var id = sink.EndpointId;
            if (!_sourceStartAttempted || CaptureUnavailable || _ring is null || _captureFormat is not { } format)
            {
                error = "Capture is unavailable.";
                return false;
            }

            if (IsCapturedEndpoint(id) || IsProtectedNative(id))
            {
                error = "The output is protected by the capture routing rules.";
                return false;
            }

            if (IsOutputRetiring(id) || _pipelines.Exists(output =>
                string.Equals(output.EndpointId, id, StringComparison.OrdinalIgnoreCase)))
            {
                error = "The previous output stream is still open.";
                return false;
            }

            ValidateDelay(attachment.DelayMilliseconds);
            if (attachment.OutputLatencyMilliseconds is { } latency && !(latency is >= 0 and <= 10_000))
            {
                throw new ArgumentOutOfRangeException(nameof(attachment), "Output latency must be in [0, 10000] milliseconds.");
            }

            pipeline = new EndpointPipeline(sink, _ring, new PipelineOptions
            {
                TargetLatencyFrames = _initialTargetFrames,
                Gain = attachment.Gain,
                StallFaultMilliseconds = _options.StallFaultMilliseconds,
            });
            pipeline.SetCalibratedOutputLatency(attachment.OutputLatencyMilliseconds, attachment.OutputLatencyMeasured);
            if (!pipeline.TryInitialize(format.SampleRate))
            {
                error = pipeline.Error;
                return false;
            }

            var timing = _options.Synchronize ? PlanAttachment(pipeline, attachment, format.SampleRate) : null;
            if (timing is not null)
            {
                var extraFrames = DelayFrames(timing.Entries[^1].Extra, format.SampleRate);
                if (!pipeline.ConfigureSynchronization(timing.Common, extraFrames))
                {
                    error = pipeline.Error;
                    return false;
                }
            }

            if (!pipeline.TryStart())
            {
                error = pipeline.Error;
                return false;
            }

            _pipelines.Add(pipeline);
            attached = true;
            _selectedEndpoints++;
            _initialized++;
            if (timing is not null)
            {
                _syncDelays[id] = attachment.DelayMilliseconds;
                if (attachment.OutputLatencyMilliseconds is { } calibration)
                {
                    _outputLatencies[id] = calibration;
                    if (attachment.OutputLatencyMeasured)
                    {
                        _measuredOutputLatencies.Add(id);
                    }
                }

                _alignmentNormalizationMs = timing.Normalization;
                foreach (var entry in timing.Entries)
                {
                    _automaticOffsets[entry.Pipeline] = entry.Automatic;
                    if (entry.Pipeline != pipeline)
                    {
                        entry.Pipeline.TryRequestSynchronization(timing.Common, DelayFrames(entry.Extra, format.SampleRate));
                    }
                }
            }

            error = null;
            return true;
        }
        catch (Exception exception)
        {
            error = Describe(exception);
            return false;
        }
        finally
        {
            if (!attached)
            {
                TryDispose((IDisposable?)pipeline ?? sink, "Dispose unattached endpoint");
            }
        }
    }

    /// <summary>Stops scheduling an output without waiting on its render thread. Control thread only.</summary>
    public bool DetachOutput(string endpointId)
    {
        if (_stopped)
        {
            return false;
        }

        var index = _pipelines.FindIndex(pipeline => string.Equals(pipeline.EndpointId, endpointId, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return false;
        }

        var pipeline = _pipelines[index];
        pipeline.SetMutedNative(true);
        pipeline.RequestStop();
        _pipelines.RemoveAt(index);
        _retiring.Add(pipeline);
        _automaticOffsets.Remove(pipeline);
        _syncDelays.Remove(endpointId);
        _outputLatencies.Remove(endpointId);
        _measuredOutputLatencies.Remove(endpointId);
        _selectedEndpoints--;
        if (pipeline.DeviceBufferFrames > 0 && _initialized > 0)
        {
            _initialized--;
        }

        return true;
    }

    /// <summary>Collects outputs whose render threads exited, including after Stop. Returns true when drained.</summary>
    public bool DrainRetiredOutputs()
    {
        for (var index = _retiring.Count - 1; index >= 0; index--)
        {
            var pipeline = _retiring[index];
            if (pipeline.Join(TimeSpan.Zero))
            {
                TryDispose(pipeline, "Dispose retired endpoint");
                _retiring.RemoveAt(index);
            }
        }

        return _retiring.Count == 0;
    }

    /// <summary>After Stop, collects retired capture and render resources without waiting on their threads.</summary>
    public bool TryCompleteShutdown()
    {
        if (!_stopped)
        {
            return false;
        }

        var outputsClosed = DrainRetiredOutputs();
        return _source.TryCompleteShutdown() && outputsClosed;
    }

    private bool IsCapturedEndpoint(string id) =>
        string.Equals(_capturedEndpointId, id, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(_options.CapturedEndpointId, id, StringComparison.OrdinalIgnoreCase);

    private bool IsProtectedNative(string id) => _nativeEndpointIds.Contains(id) &&
        RoutingValidator.MustMuteAfterDefaultChange(_options.SourceKind, id, id, _options.AllowNative);

    private AlignmentPlan PlanAttachment(EndpointPipeline joining, OutputAttachment attachment, int rate)
    {
        var candidates = _pipelines.Where(pipeline => pipeline.State is PipelineState.Ready or PipelineState.Running)
            .Append(joining).ToArray();
        var lowLatency = _options.SyncMode == SyncMode.LowLatency;
        var common = lowLatency
            ? candidates.Max(pipeline => pipeline.DeviceBufferFrames) + SyncBudget.Frames(SyncBudget.LowLatencyMarginMilliseconds, rate)
            : candidates.Max(pipeline => pipeline.InitialReaderTargetFrames);
        var cap = lowLatency ? SyncBudget.LowLatencyAutomaticAlignmentCapMilliseconds : MaximumEndpointDelayMilliseconds;
        var presentations = candidates.Select(pipeline => pipeline.DeviceBufferFrames * 1000d / rate +
            (pipeline.StreamLatencyMilliseconds ?? 0) +
            (pipeline == joining ? attachment.OutputLatencyMilliseconds ?? 0 : _outputLatencies.GetValueOrDefault(pipeline.EndpointId))).ToArray();
        var slowest = presentations.Max();
        var entries = candidates.Select((pipeline, index) =>
        {
            var automatic = Math.Min(cap, slowest - presentations[index]);
            var manual = pipeline == joining ? attachment.DelayMilliseconds : _syncDelays.GetValueOrDefault(pipeline.EndpointId);
            return new AlignmentEntry(pipeline, automatic, automatic + manual);
        }).ToArray();
        var normalization = entries.Min(entry => entry.Extra);
        for (var index = 0; index < entries.Length; index++)
        {
            var entry = entries[index] with { Extra = entries[index].Extra - normalization };
            if (entry.Extra > MaximumEndpointDelayMilliseconds + 1e-9)
            {
                throw new InvalidOperationException("The updated alignment exceeds the per-output delay limit.");
            }

            if (entry.Pipeline.DescribeSyncBudgetViolation(common, DelayFrames(entry.Extra, rate)) is { } reason)
            {
                throw new InvalidOperationException(reason);
            }

            entries[index] = entry;
        }

        return new AlignmentPlan(common, normalization, entries);
    }

    private sealed record AlignmentPlan(int Common, double Normalization, AlignmentEntry[] Entries);
    private sealed record AlignmentEntry(EndpointPipeline Pipeline, double Automatic, double Extra);
}
