using System.Diagnostics;
using Sonicast.Core.Audio;
using Sonicast.Core.Buffers;
using Sonicast.Core.Rendering;

namespace Sonicast.Core.Tests.Rendering;

public sealed class EndpointPipelineTests
{
    [Fact]
    public void BackendStopFailureIsContainedAndInspectable()
    {
        using var sink = new ControlledSink { FailCleanup = true };
        using var pipeline = CreatePipeline(sink, new BroadcastRing(2, 1024));
        pipeline.Start();
        try
        {
            Assert.True(sink.Waiting.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        }
        finally
        {
            pipeline.RequestStop();
            sink.Resume.Set();
            Assert.True(pipeline.Join(TimeSpan.FromSeconds(5)));
        }

        var snapshot = pipeline.GetSnapshot();
        Assert.Equal(PipelineState.Faulted, snapshot.State);
        Assert.Contains("injected cleanup failure", snapshot.Error);
        Assert.Equal(sink.StartThread, sink.StopThread);
        Assert.Equal(1, sink.Writes); // Prefill only: no extra write once cancellation releases the wait.
    }

    [Fact]
    public void PublishesFrameClockAndProcessingDurationAndClampsRealOutput()
    {
        using var sink = new ControlledSink();
        var ring = new BroadcastRing(2, 8192);
        using var pipeline = CreatePipeline(sink, ring);
        pipeline.Start();
        try
        {
            Assert.True(sink.Waiting.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Null(ring.GetCaptureTiming());
            var before = Stopwatch.GetTimestamp();
            var tone = new float[4096];
            for (var i = 0; i < tone.Length; i += 2)
            {
                tone[i] = float.PositiveInfinity;
                tone[i + 1] = 1.2f;
            }
            ring.Write(tone);
            var capture = Assert.IsType<CaptureTiming>(ring.GetCaptureTiming());
            Assert.Equal(tone.Length / 2, capture.PublishedFrames);
            Assert.InRange(capture.HostTimestamp, before, Stopwatch.GetTimestamp());
            sink.Resume.Set();
            Assert.True(SpinWait.SpinUntil(() => pipeline.GetSnapshot().LastRenderTiming.HasValue, TimeSpan.FromSeconds(5)));
            var snapshot = pipeline.GetSnapshot();
            Assert.True(snapshot.FramesRead > 0);
            Assert.True(snapshot.LastProcessingDuration >= TimeSpan.Zero);
            Assert.InRange(snapshot.LastRenderTiming!.Value.HostTimestamp, before, Stopwatch.GetTimestamp());
            Assert.Equal(ChannelMapper.MinusOneDbfs, sink.Peak);
            Assert.Equal(0f, sink.LeftPeak);
        }
        finally
        {
            pipeline.RequestStop();
            sink.Resume.Set();
            Assert.True(pipeline.Join(TimeSpan.FromSeconds(5)));
        }
    }

    [Fact]
    public void RepeatedEmptyDeviceSignalsFaultInsteadOfSpinningForever()
    {
        using var sink = new ControlledSink { OnlySpuriousSignals = true };
        using var pipeline = new EndpointPipeline(sink, new BroadcastRing(2, 1024), new PipelineOptions
        {
            StallFaultMilliseconds = 40,
        });
        Assert.True(pipeline.TryInitialize(48_000));
        pipeline.Start();
        try
        {
            Assert.True(pipeline.Join(TimeSpan.FromSeconds(5)));
            var snapshot = pipeline.GetSnapshot();
            Assert.Equal(PipelineState.Faulted, snapshot.State);
            Assert.Contains("Device did not accept audio", snapshot.Error);
            Assert.Equal(0, sink.Writes);
        }
        finally
        {
            pipeline.RequestStop();
            Assert.True(pipeline.Join(TimeSpan.FromSeconds(5)));
        }
    }

    [Fact]
    public void InvalidGainFailsBeforeBackendInitialization()
    {
        using var sink = new ControlledSink();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new EndpointPipeline(sink, new BroadcastRing(2, 64), new PipelineOptions { Gain = float.NaN }));
    }

    private static EndpointPipeline CreatePipeline(ControlledSink sink, BroadcastRing ring)
    {
        var pipeline = new EndpointPipeline(sink, ring, new PipelineOptions
        {
            TargetLatencyFrames = 128,
            TimingSampleMilliseconds = 1,
        });
        Assert.True(pipeline.TryInitialize(48_000));
        return pipeline;
    }

    private sealed class ControlledSink : IRenderSink
    {
        private int _writes;
        private int _disposed;
        private float _peak;
        private float _leftPeak;
        public ManualResetEventSlim Waiting { get; } = new();
        public ManualResetEventSlim Resume { get; } = new();
        public string EndpointId => "fake:controlled";
        public string DisplayName => EndpointId;
        public AudioFormat Format { get; private set; }
        public int BufferFrames => 64;
        public double? StreamLatencyMilliseconds => null;
        public bool FailCleanup { get; init; }
        public bool OnlySpuriousSignals { get; init; }
        public int Writes => Volatile.Read(ref _writes);
        public float Peak => Volatile.Read(ref _peak);
        public float LeftPeak => Volatile.Read(ref _leftPeak);
        public int StartThread { get; private set; }
        public int StopThread { get; private set; }

        public void Initialize(int sampleRate) => Format = AudioFormat.Float32(sampleRate, 2);
        public void Start() => StartThread = Environment.CurrentManagedThreadId;
        public void Stop()
        {
            StopThread = Environment.CurrentManagedThreadId;
            if (FailCleanup)
            {
                throw new InvalidOperationException("injected cleanup failure");
            }
        }

        public bool WaitForBufferRequest(int timeoutMilliseconds)
        {
            if (OnlySpuriousSignals)
            {
                return true;
            }

            Waiting.Set();
            if (!Resume.Wait(timeoutMilliseconds))
            {
                return false;
            }

            Resume.Reset();
            return true;
        }

        public int GetWritableFrames() => OnlySpuriousSignals ? 0 : BufferFrames;
        public int GetPaddingFrames() => 0;
        public void Write(ReadOnlySpan<float> interleaved)
        {
            var peak = Peak;
            var leftPeak = LeftPeak;
            for (var i = 0; i < interleaved.Length; i += 2)
            {
                var left = Math.Abs(interleaved[i]);
                leftPeak = Math.Max(leftPeak, left);
                peak = Math.Max(peak, Math.Max(left, Math.Abs(interleaved[i + 1])));
            }

            Volatile.Write(ref _leftPeak, leftPeak);
            Volatile.Write(ref _peak, peak);
            Interlocked.Increment(ref _writes);
        }

        public bool TryGetTiming(out RenderTiming timing)
        {
            timing = new RenderTiming((long)Writes * BufferFrames, Stopwatch.GetTimestamp());
            return true;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Waiting.Dispose();
                Resume.Dispose();
            }
        }
    }
}
