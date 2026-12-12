using System.Collections.Concurrent;
using Sonicast.Audio.Windows;
using Sonicast.Core.Audio;
using Sonicast.Core.Endpoints;
using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Routing;
using Sonicast.Core.Synchronization;
using Sonicast.Core.Tests.Fakes;
using Sonicast.Desktop.Audio;

namespace Sonicast.Desktop.Tests;

public sealed class EnginePlaybackTests
{
    [Fact]
    public async Task EngineMeterGainNativeProtectionAndCleanupWorkTogether()
    {
        await using var rig = new SessionRig(["a", "b"]);
        rig.WaitFor("a", OutputLifecycle.Active);
        rig.WaitFor("b", OutputLifecycle.Active);
        var first = rig.Sink("a");
        var second = rig.Sink("b");
        Poll.UntilOrFail(() => first.NonSilentSamples > 0 && second.NonSilentSamples > 0, "both render streams");
        Assert.InRange(rig.Run.TakePeak(), 0.18f, 0.2f);

        var writes = second.WriteCalls;
        rig.Run.SetControls(new PlaybackControls([new("a", 0.5f, null), new("b", 0, null)], 1, true));
        Poll.UntilOrFail(() => second.WriteCalls > writes + 5 && second.CopyLastSamples().All(sample => sample == 0),
            "live zero gain on the second endpoint");

        rig.Native(null, "a");
        rig.WaitFor("a", OutputLifecycle.Protected);
        Assert.Equal(OutputLifecycle.Active, rig.Route("b"));
        Poll.UntilOrFail(() => first.DisposeCount == 1, "protected output disposal");
        rig.Native([], null);
        rig.WaitFor("a", OutputLifecycle.Active);
        Assert.Equal(2, rig.OpenCount("a"));
        await rig.StopAsync();
        Assert.Equal(1, second.DisposeCount);
        Assert.Empty(rig.Run.State.Snapshot!.ShutdownErrors);
    }

    [Fact]
    public async Task HotAddAndRemoveDoNotRestartCaptureOrHealthyOutput()
    {
        await using var rig = new SessionRig(["a"]);
        rig.WaitFor("a", OutputLifecycle.Active);
        var first = rig.Sink("a");
        var frameCount = rig.Run.State.Snapshot!.FramesCaptured;
        rig.SetDevices(["a", "b"]);
        rig.Select(["a", "b"]);
        rig.WaitFor("b", OutputLifecycle.Active);
        Assert.NotNull(rig.Run.State.Snapshot?.Endpoints.Single(endpoint => endpoint.EndpointId == "b").Synchronization);
        rig.Select(["a"]);
        Poll.UntilOrFail(() => rig.Sink("b").DisposeCount == 1, "detached output disposal");
        Assert.Same(first, rig.Sink("a"));
        Assert.Equal(1, first.StartCount);
        Assert.Equal(0, first.StopCount);
        Assert.Equal(1, rig.CaptureStarts);
        Assert.True(rig.Run.State.Snapshot!.FramesCaptured >= frameCount);
    }

    [Fact]
    public async Task AllOutputsCanDisappearAndReturnWithoutRestartingCapture()
    {
        await using var rig = new SessionRig(["a", "b"]);
        rig.WaitFor("a", OutputLifecycle.Active);
        rig.WaitFor("b", OutputLifecycle.Active);
        var retired = new List<FakeRenderSink>();
        for (var repeat = 0; repeat < 4; repeat++)
        {
            var beforeA = rig.Sink("a");
            var beforeB = rig.Sink("b");
            retired.AddRange([beforeA, beforeB]);
            rig.SetDevices([]);
            rig.WaitFor("a", OutputLifecycle.Disconnected);
            rig.WaitFor("b", OutputLifecycle.Disconnected);
            Assert.True(rig.Run.State.Waiting);

            rig.SetDevices(["a", "b"]);
            rig.WaitFor("a", OutputLifecycle.Active);
            rig.WaitFor("b", OutputLifecycle.Active);
            Assert.NotSame(beforeA, rig.Sink("a"));
            Assert.NotSame(beforeB, rig.Sink("b"));
        }

        Assert.Equal(1, rig.CaptureStarts);
        Assert.All(retired, sink => Assert.Equal(1, sink.DisposeCount));
    }

    [Fact]
    public async Task FaultedOutputReopensAgainstAFreshCatalogWhileAnotherKeepsPlaying()
    {
        await using var rig = new SessionRig(["b", "a"], failFirstA: true);
        rig.WaitFor("b", OutputLifecycle.Active);
        var healthy = rig.Sink("b");
        Poll.UntilOrFail(() => rig.OpenCount("a") >= 2 && rig.Route("a") == OutputLifecycle.Active, "device invalidation recovery");
        Assert.True(rig.InventoryReads >= 2);
        Assert.Equal(1, rig.CaptureStarts);
        Assert.Equal(0, healthy.StopCount);
        Assert.NotNull(rig.Run.State.Snapshot?.Endpoints.Single(endpoint => endpoint.EndpointId == "a").Synchronization);
    }

    [Fact]
    public async Task SuspendClosesStreamsAndResumeRecreatesOneCaptureGeneration()
    {
        await using var rig = new SessionRig(["a", "b"]);
        rig.WaitFor("a", OutputLifecycle.Active);
        rig.WaitFor("b", OutputLifecycle.Active);
        var a = rig.Sink("a");
        var b = rig.Sink("b");
        rig.Run.Post(new SessionEvent(SessionEventKind.Suspend));
        rig.WaitFor("a", OutputLifecycle.Recovering);
        Assert.Equal(1, a.DisposeCount);
        Assert.Equal(1, b.DisposeCount);

        rig.Run.Post(new SessionEvent(SessionEventKind.Resume));
        rig.WaitFor("a", OutputLifecycle.Active);
        rig.WaitFor("b", OutputLifecycle.Active);
        Assert.Equal(2, rig.CaptureStarts);
        Assert.NotSame(a, rig.Sink("a"));
    }

    [Fact]
    public async Task CaptureFailureRecreatesTheEngineWithTheSameSelectedOutputs()
    {
        await using var rig = new SessionRig(["a", "b"]);
        rig.WaitFor("a", OutputLifecycle.Active);
        rig.WaitFor("b", OutputLifecycle.Active);
        var first = rig.Sink("a");
        var second = rig.Sink("b");
        rig.FaultCapture();
        Poll.UntilOrFail(() => rig.CaptureStarts == 2 && rig.OpenCount("a") == 2 && rig.OpenCount("b") == 2,
            "a new capture generation after the source fault");
        rig.WaitFor("a", OutputLifecycle.Active);
        rig.WaitFor("b", OutputLifecycle.Active);
        Assert.Equal(1, first.DisposeCount);
        Assert.Equal(1, second.DisposeCount);
    }

    [Fact]
    public async Task AutoReconnectCanBeDisabledAndManualRetryStillWorks()
    {
        await using var rig = new SessionRig(["a"], autoReconnect: false);
        rig.WaitFor("a", OutputLifecycle.Active);
        var original = rig.Sink("a");
        rig.SetDevices([]);
        rig.WaitFor("a", OutputLifecycle.Disconnected);
        rig.SetDevices(["a"]);
        rig.WaitFor("a", OutputLifecycle.Available);
        Assert.Equal(1, rig.OpenCount("a"));
        rig.Run.Post(new SessionEvent(SessionEventKind.Retry, "a"));
        rig.WaitFor("a", OutputLifecycle.Active);
        Assert.NotSame(original, rig.Sink("a"));
    }

    [Fact]
    public void BackoffStopsAfterFiveRetriesAndCanBeResetByANewEvent()
    {
        var retry = new RecoverySchedule();
        retry.Reset(100);
        foreach (var delay in new[] { 250, 500, 1000, 2000, 4000 })
        {
            retry.Failed(100, true);
            Assert.Equal(100 + delay, retry.Due);
        }

        retry.Failed(100, true);
        Assert.True(retry.Exhausted);
        retry.Reset(200);
        Assert.Equal(200, retry.Due);
        retry.Failed(200, false);
        Assert.True(retry.Exhausted);
    }

    private sealed class SessionRig : IPlaybackDevices, IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        private readonly ConcurrentDictionary<string, ConcurrentQueue<FakeRenderSink>> _sinks = new();
        private readonly Task _worker;
        private readonly bool _failFirstA;
        private readonly bool _autoReconnect;
        private string[] _devices;
        private string[]? _native = [];
        private int _captureStarts;
        private int _inventoryReads;
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2213", Justification = "The active engine owns and disposes the source.")]
        private FakeAudioSource? _source;

        public SessionRig(string[] outputs, bool autoReconnect = true, bool failFirstA = false)
        {
            _devices = outputs;
            _autoReconnect = autoReconnect;
            _failFirstA = failFirstA;
            var targets = Requests(outputs);
            Run = new PlaybackRun(_stop.Token, _stop.Token, new PlaybackControls(targets, 1, autoReconnect));
            var request = new PlaybackRequest(ApplicationSource.SystemAudio, targets, 1, true, SyncMode.Synchronized, 60, null, autoReconnect);
            _worker = Task.Factory.StartNew(() => new EnginePlayback(this, request, Run).Run(), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public PlaybackRun Run { get; }
        public int CaptureStarts => Volatile.Read(ref _captureStarts);
        public int InventoryReads => Volatile.Read(ref _inventoryReads);
        public FakeRenderSink Sink(string id) => _sinks[id].Last();
        public int OpenCount(string id) => _sinks.TryGetValue(id, out var sinks) ? sinks.Count : 0;
        public void WaitFor(string id, OutputLifecycle expected) =>
            Poll.UntilOrFail(() => Route(id) == expected, $"{id} became {expected}");

        public OutputLifecycle? Route(string id) =>
            Run.State.Routes?.FirstOrDefault(route => route.Id == id)?.Lifecycle;

        public void SetDevices(string[] ids)
        {
            Volatile.Write(ref _devices, ids);
            Run.Post(new SessionEvent(SessionEventKind.Endpoint));
        }

        public void Select(string[] ids) => Run.SetControls(new PlaybackControls(Requests(ids), 1, _autoReconnect));

        public void Native(string[]? ids, string? hint)
        {
            Volatile.Write(ref _native, ids);
            Run.Post(new SessionEvent(SessionEventKind.Default, hint));
        }

        public IReadOnlyList<EndpointInfo> ReadOutputs()
        {
            Interlocked.Increment(ref _inventoryReads);
            return Volatile.Read(ref _devices).Select(id => new EndpointInfo
            {
                Id = id,
                FriendlyName = id,
                State = EndpointState.Active,
                MixFormat = AudioFormat.Float32(48000, 2),
            }).ToArray();
        }

        public IReadOnlyList<string>? ReadNative() => Volatile.Read(ref _native);

        public void FaultCapture() => Volatile.Read(ref _source)!.SimulateFault(new InvalidOperationException("Capture device invalidated."));

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The engine owns the source and metering wrapper.")]
        public SonicastEngine CreateEngine(PlaybackRequest request, PlaybackRun run)
        {
            var source = new FakeAudioSource(amplitude: 0.2f);
            var engine = new SonicastEngine(new MeteredSource(source, run), [],
                new EngineOptions { SourceKind = SourceKind.ProcessLoopback, StartWithoutOutputs = true, Synchronize = true });
            Volatile.Write(ref _source, source);
            Interlocked.Increment(ref _captureStarts);
            return engine;
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "Attachment consumes the render sink.")]
        public bool Attach(SonicastEngine engine, PlaybackRequest request, EndpointInfo endpoint, OutputRequest output,
            out string? error, out string? notice)
        {
            var sinks = _sinks.GetOrAdd(endpoint.Id, _ => new());
            var sink = new FakeRenderSink(endpoint.Id)
            {
                ThrowAfterNWrites = endpoint.Id == "a" && _failFirstA && sinks.IsEmpty ? 6 : null,
            };
            sinks.Enqueue(sink);
            notice = null;
            return engine.TryAttachOutput(sink, new OutputAttachment(0), out error);
        }

        private static OutputRequest[] Requests(string[] ids) => ids.Select(id => new OutputRequest(id, 1, null)).ToArray();

        public async Task StopAsync()
        {
            await _stop.CancelAsync();
            await _worker.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await StopAsync();
            }
            finally
            {
                Run.Dispose();
                _stop.Dispose();
            }
        }
    }

    [Fact]
    public async Task EngineLeaseRejectsAnotherControlThreadAndCanBeReacquired()
    {
        var result = await Task.Run(() =>
        {
            var name = @"Local\Sonicast.Tests." + Environment.ProcessId;
            using (var owner = EngineSessionLease.TryAcquire(name))
            {
                Assert.NotNull(owner);
                var acquired = true;
                var contender = new Thread(() =>
                {
                    using var other = EngineSessionLease.TryAcquire(name);
                    acquired = other is not null;
                });
                contender.Start();
                contender.Join();
                Assert.False(acquired);
            }

            using var next = EngineSessionLease.TryAcquire(name);
            return next is not null;
        }, TestContext.Current.CancellationToken);
        Assert.True(result);
    }
}
