using Sonicast.Core.Rendering;
using Sonicast.Core.Synchronization;

namespace Sonicast.Core.Tests.Synchronization;

/// <summary>Review L1: ring under/overrun resets the controller only; the render-clock tracker survives.</summary>
public sealed class QueueResetTests
{
    private const int Rate = 48_000;
    private const int Target = 2880;
    private const double Step = 0.05;

    [Fact]
    public void LockIsReacquiredAfterTheStabilityWindowAloneFollowingASilenceGap()
    {
        var queueOnly = SilenceGap(fullReset: false);
        var full = SilenceGap(fullReset: true);
        Assert.False(queueOnly.LockedDuringGap);
        Assert.False(full.LockedDuringGap);
        // 2 s of stable error is the minimum; keeping clock history avoids waiting for a new drift estimate.
        Assert.InRange(queueOnly.SecondsToRelock, 2.0, 2.2);
        Assert.True(full.SecondsToRelock > queueOnly.SecondsToRelock + 1.5,
            $"full reset relocks after {full.SecondsToRelock:F2} s, queue reset after {queueOnly.SecondsToRelock:F2} s");
        Assert.True(queueOnly.DriftKnownAfterReset);
        Assert.False(full.DriftKnownAfterReset);
    }

    [Fact]
    public void RealClockDiscontinuityStillResetsTrackingAndPreventsFalseLock()
    {
        var sync = new EndpointSynchronizer(Rate, Target);
        double t = 0;
        long position = 0;
        for (; t < 10; t += Step)
        {
            Tick(sync, t, ref position, playing: true);
        }

        Assert.Equal(EndpointSyncState.SoftwareLocked, sync.GetSnapshot(EndpointSynchronizerTests.Ticks(t)).State);

        // The device clock restarts from zero (for example after a stream reset); two agreeing samples confirm it.
        position = 0;
        double discontinuity = t;
        double? confirmed = null;
        double? relocked = null;
        for (; t < discontinuity + 12; t += Step)
        {
            Tick(sync, t, ref position, playing: true);
            var snapshot = sync.GetSnapshot(EndpointSynchronizerTests.Ticks(t));
            if (confirmed is null && snapshot.State == EndpointSyncState.Recovering)
            {
                // A new epoch needs two agreeing observations (0.25 s apart) before it is trusted.
                confirmed = t;
                Assert.Null(snapshot.EstimatedDriftPpm);
            }
            else if (confirmed is not null && relocked is null && snapshot.State == EndpointSyncState.SoftwareLocked)
            {
                relocked = t;
            }
        }

        Assert.NotNull(confirmed);
        Assert.InRange(confirmed.Value - discontinuity, 0, 0.6);
        // Tracking restarted: lock needs a fresh drift estimate plus the 2 s stability window.
        Assert.NotNull(relocked);
        Assert.True(relocked.Value - confirmed.Value > 3, $"relocked {relocked.Value - confirmed.Value:F2} s after the discontinuity");
    }

    [Fact]
    public void QueueResetDoesNotDeclareLockWhileBufferingOrBeforeTheStabilityWindow()
    {
        var sync = new EndpointSynchronizer(Rate, Target);
        Assert.Equal(EndpointSyncState.Initializing, sync.GetSnapshot(0).State);
        sync.ResetQueue();
        Assert.Equal(EndpointSyncState.Initializing, sync.GetSnapshot(0).State);
        double t = 0;
        long position = 0;
        for (; t < 1.9; t += Step)
        {
            Tick(sync, t, ref position, playing: true);
            Assert.NotEqual(EndpointSyncState.SoftwareLocked, sync.GetSnapshot(EndpointSynchronizerTests.Ticks(t)).State);
        }
    }

    private static (bool LockedDuringGap, double SecondsToRelock, bool DriftKnownAfterReset) SilenceGap(bool fullReset)
    {
        var sync = new EndpointSynchronizer(Rate, Target);
        double t = 0;
        long position = 0;
        for (; t < 10; t += Step)
        {
            Tick(sync, t, ref position, playing: true);
        }

        Assert.Equal(EndpointSyncState.SoftwareLocked, sync.GetSnapshot(EndpointSynchronizerTests.Ticks(t)).State);
        if (fullReset)
        {
            sync.Reset();
        }
        else
        {
            sync.ResetQueue();
        }

        // A loopback source that delivers no packets for 0.5 s: the reader primes again while the device keeps
        // rendering silence and its clock keeps running.
        bool lockedDuringGap = false;
        for (double end = t + 0.5; t < end; t += Step)
        {
            Tick(sync, t, ref position, playing: false);
            lockedDuringGap |= sync.GetSnapshot(EndpointSynchronizerTests.Ticks(t)).State == EndpointSyncState.SoftwareLocked;
        }

        bool driftKnown = sync.GetSnapshot(EndpointSynchronizerTests.Ticks(t)).EstimatedDriftPpm.HasValue;
        double resume = t;
        for (; t < resume + 20; t += Step)
        {
            Tick(sync, t, ref position, playing: true);
            if (sync.GetSnapshot(EndpointSynchronizerTests.Ticks(t)).State == EndpointSyncState.SoftwareLocked)
            {
                return (lockedDuringGap, t - resume + Step, driftKnown);
            }
        }

        return (lockedDuringGap, double.PositiveInfinity, driftKnown);
    }

    private static void Tick(EndpointSynchronizer sync, double t, ref long position, bool playing)
    {
        long now = EndpointSynchronizerTests.Ticks(t);
        sync.NoteRequestFrames((int)(Rate * Step));
        sync.Update(Target, Step, playing, now);
        position += (long)(Rate * Step);
        if (Math.Abs((t / 0.25) - Math.Round(t / 0.25)) < 1e-6)
        {
            sync.Observe(new RenderTiming(position, now), now);
        }
    }
}
