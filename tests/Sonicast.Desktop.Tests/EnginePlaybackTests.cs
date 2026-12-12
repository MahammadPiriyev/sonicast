using Sonicast.Audio.Windows;
using Sonicast.Core.Capture;
using Sonicast.Core.Engine;
using Sonicast.Core.Rendering;
using Sonicast.Core.Routing;
using Sonicast.Core.Tests.Fakes;
using Sonicast.Desktop.Audio;

namespace Sonicast.Desktop.Tests;

public sealed class EnginePlaybackTests
{
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "The metered source owns the tone, and the engine owns the source and both test sinks.")]
    public async Task EngineMeterGainNativeProtectionAndCleanupWorkTogether()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var run = new PlaybackRun(cancel.Token, cancel.Token, [1f, 0.5f]);
        var first = new FakeRenderSink("fake:first");
        var second = new FakeRenderSink("fake:second");
        using var engine = new SonicastEngine(new MeteredSource(new ToneSource(440, 0.2f, 48000, 2), run),
            [first, second], new EngineOptions { SourceKind = SourceKind.ProcessLoopback });
        var changed = 0;
        var worker = Task.Factory.StartNew(() => EnginePlayback.Run(engine, run,
            [first.EndpointId, second.EndpointId],
            () =>
            {
                engine.OnNativeEndpointsChanged(Volatile.Read(ref changed) == 2 ? [first.EndpointId] : []);
                return null;
            }, () => Interlocked.CompareExchange(ref changed, 2, 1) == 1, null),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            Poll.UntilOrFail(() => run.State.Running && first.NonSilentSamples > 0 && second.NonSilentSamples > 0,
                "both simulated render pipelines");
            Assert.InRange(run.TakePeak(), 0.18f, 0.2f);
            var beforeChange = second.WriteCalls;
            run.SetGains([0.5f, 0f]);
            Poll.UntilOrFail(() => second.WriteCalls > beforeChange + 5 && second.CopyLastSamples().All(sample => sample == 0),
                "live zero gain on the second endpoint");
            Assert.Equal(PipelineState.Running, engine.Pipelines[0].State);
            Interlocked.Exchange(ref changed, 1);
            Poll.UntilOrFail(() => run.State.Snapshot?.Endpoints[0].State == PipelineState.MutedNative,
                "notification-driven native output protection");
        }
        finally
        {
            cancel.Cancel();
            await worker.WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);
        }

        Assert.False(run.State.Running);
        Assert.Equal(1, first.DisposeCount);
        Assert.Equal(1, second.DisposeCount);
        Assert.Empty(run.State.Snapshot!.ShutdownErrors);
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
