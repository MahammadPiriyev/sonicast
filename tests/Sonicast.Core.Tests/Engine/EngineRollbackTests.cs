using Sonicast.Core.Audio;
using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Tests.Fakes;

namespace Sonicast.Core.Tests.Engine;

[Collection(EngineCollection.Name)]
public sealed class EngineRollbackTests
{
    [Fact]
    public void FailedPartialCaptureStart_StopsCaptureAndDisposesAllOwnedResources()
    {
#pragma warning disable CA2000 // The engine owns the test doubles once its constructor returns.
        var source = new ProbeSource { FailStart = true, FailStop = true, FailDispose = true };
        var first = new ProbeSink("fake:first") { FailDispose = true };
        var second = new ProbeSink("fake:second");
        using var engine = new SonicastEngine(source, [first, second], new());
#pragma warning restore CA2000

        Assert.Equal(EngineStartResult.CaptureFailed, engine.Start());
        Assert.False(source.Active);
        Assert.Equal(1, source.StopCount);
        Assert.Equal(1, source.DisposeCount);
        Assert.Equal(1, first.DisposeCount);
        Assert.Equal(1, second.DisposeCount);
        Assert.Equal(0, first.StartCount);
        Assert.Equal(0, second.StartCount);
        Assert.Contains("capture start", engine.GetSnapshot().SourceFault, StringComparison.Ordinal);
        Assert.Collection(engine.ShutdownErrors,
            error => Assert.Contains("source stop", error, StringComparison.Ordinal),
            error => Assert.Contains("sink dispose", error, StringComparison.Ordinal),
            error => Assert.Contains("source dispose", error, StringComparison.Ordinal));

        Assert.Empty(engine.Stop());
        Assert.Equal(1, source.DisposeCount);
        Assert.Equal(1, first.DisposeCount);
        Assert.Equal(1, second.DisposeCount);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(48000, 0)]
    [InlineData(1, 2)]
    [InlineData(int.MaxValue, 2)]
    public void InvalidCaptureFormatOrRingSize_RollsBackBeforeOpeningAnySink(int sampleRate, int channels)
    {
#pragma warning disable CA2000 // The engine owns the test doubles once its constructor returns.
        var source = new ProbeSource { Format = AudioFormat.Float32(sampleRate, channels) };
        var first = new ProbeSink("fake:bad-dispose") { FailDispose = true };
        var second = new ProbeSink("fake:unopened");
        using var engine = new SonicastEngine(source, [first, second], new() { RingSeconds = 0.5 });
#pragma warning restore CA2000

        Assert.Equal(EngineStartResult.CaptureFailed, engine.Start());
        Assert.Equal(0, source.StopCount);
        Assert.Equal(1, source.DisposeCount);
        Assert.Equal(0, first.InitializeCount);
        Assert.Equal(0, second.InitializeCount);
        Assert.Equal(1, first.DisposeCount);
        Assert.Equal(1, second.DisposeCount);
        Assert.Null(engine.GetSnapshot().CaptureFormat);
        Assert.Single(engine.ShutdownErrors);
    }

    [Fact]
    public void SecondStartCannotResetActiveSessionOrAllocateAnotherPipeline()
    {
        using var rig = new EngineRig(1);
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllAudible();
        var engine = rig.Engine!;
        var pipeline = Assert.Single(engine.Pipelines);
        var frames = engine.GetSnapshot().RingFramesWritten;

        Assert.Throws<InvalidOperationException>(() => engine.Start());

        Assert.Same(pipeline, Assert.Single(engine.Pipelines));
        Assert.Equal(1, rig.Source.InitializeCount);
        Assert.Equal(1, rig.Source.StartCount);
        Assert.Equal(0, rig.Source.StopCount);
        Assert.Equal(1, rig.Sinks[0].InitializeCount);
        Assert.True(engine.GetSnapshot().RingFramesWritten >= frames);
    }

    [Fact]
    public void SnapshotSessionTimeStopsAdvancingAfterTeardown()
    {
        using var rig = new EngineRig(1);
        Assert.Equal(EngineStartResult.Started, rig.Start());
        rig.WaitAllAudible();
        var engine = rig.Engine!;
        var running = engine.GetSnapshot();

        Assert.Empty(engine.Stop());

        var stopped = engine.GetSnapshot();
        Assert.True(engine.IsDead);
        Assert.True(running.Elapsed > TimeSpan.Zero);
        Assert.True(stopped.Elapsed >= running.Elapsed);
        Assert.Equal(stopped.Elapsed, engine.GetSnapshot().Elapsed);
    }

    [Fact]
    public void SynchronousRenderLaunchFailure_StopsCaptureIfNoOtherOutputStarts()
    {
#pragma warning disable CA2000 // The engine owns both test doubles after construction.
        var source = new ProbeSource();
        var sink = new ProbeSink("fake:launch") { FailNextDisplayNameRead = true };
        using var engine = new SonicastEngine(source, [sink], new());
#pragma warning restore CA2000

        Assert.Equal(EngineStartResult.NoUsableEndpoint, engine.Start());

        Assert.False(source.Active);
        Assert.Equal(1, source.StopCount);
        Assert.Equal(1, source.DisposeCount);
        Assert.Equal(1, sink.InitializeCount);
        Assert.Equal(0, sink.StartCount);
        Assert.Equal(1, sink.DisposeCount);
        var endpoint = Assert.Single(engine.GetSnapshot().Endpoints);
        Assert.Equal(PipelineState.Failed, endpoint.State);
        Assert.Contains("thread name", endpoint.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void FinalSnapshotPreservesDiagnosticsReleasedBySourceDisposal()
    {
#pragma warning disable CA2000 // The engine owns both test doubles after construction.
        var source = new ProbeSource { PublishFinalDiagnostics = true };
        var sink = new ProbeSink("fake:final-diagnostics");
        using var engine = new SonicastEngine(source, [sink], new());
#pragma warning restore CA2000

        Assert.Equal(EngineStartResult.Started, engine.Start());
        Assert.Empty(engine.Stop());
        Assert.Equal(0, source.FramesProduced);
        Assert.Null(source.Fault);

        var snapshot = engine.GetSnapshot();
        Assert.Equal(123, snapshot.FramesCaptured);
        Assert.Equal("synthetic source", snapshot.Source);
        Assert.Contains("final capture fault", snapshot.SourceFault, StringComparison.Ordinal);
    }

    private sealed class ProbeSource : IAudioSource
    {
        public bool FailStart { get; init; }
        public bool PublishFinalDiagnostics { get; init; }
        public bool FailStop { get; init; }
        public bool FailDispose { get; init; }
        public int StopCount { get; private set; }
        public int DisposeCount { get; private set; }
        public bool Active { get; private set; }
        public string Description => DisposeCount == 0 ? "synthetic source" : "disposed source";
        public AudioFormat Format { get; init; } = AudioFormat.Float32(48000, 2);
        public long FramesProduced { get; private set; }
        public Exception? Fault { get; private set; }
        public void Initialize() { }
        public void Start(IFrameWriter writer)
        {
            Active = true;
            if (FailStart)
            {
                throw new InvalidOperationException("injected capture start failure");
            }
        }

        public void Stop()
        {
            StopCount++;
            Active = false;
            if (PublishFinalDiagnostics)
            {
                FramesProduced = 123;
                Fault = new InvalidOperationException("injected final capture fault");
            }

            if (FailStop)
            {
                throw new InvalidOperationException("injected source stop failure");
            }
        }

        public void Dispose()
        {
            DisposeCount++;
            FramesProduced = 0;
            Fault = null;
            if (FailDispose)
            {
                throw new InvalidOperationException("injected source dispose failure");
            }
        }
    }

    private sealed class ProbeSink(string endpointId) : IRenderSink
    {
        public bool FailDispose { get; init; }
        public bool FailNextDisplayNameRead { get; set; }
        public int InitializeCount { get; private set; }
        public int StartCount { get; private set; }
        public int DisposeCount { get; private set; }
        public string EndpointId => endpointId;
        public string DisplayName
        {
            get
            {
                if (FailNextDisplayNameRead)
                {
                    FailNextDisplayNameRead = false;
                    throw new InvalidOperationException("injected render thread name failure");
                }

                return endpointId;
            }
        }
        public AudioFormat Format { get; private set; }
        public int BufferFrames => 128;
        public double? StreamLatencyMilliseconds => null;
        public int GetWritableFrames() => 0;
        public int GetPaddingFrames() => 0;
        public bool WaitForBufferRequest(int timeoutMilliseconds) => false;
        public void Write(ReadOnlySpan<float> interleaved) { }
        public bool TryGetTiming(out RenderTiming timing)
        {
            timing = default;
            return false;
        }

        public void Initialize(int sampleRate)
        {
            InitializeCount++;
            Format = AudioFormat.Float32(sampleRate, 2);
        }

        public void Start() => StartCount++;
        public void Stop() { }
        public void Dispose()
        {
            DisposeCount++;
            if (FailDispose)
            {
                throw new InvalidOperationException("injected sink dispose failure");
            }
        }
    }
}
