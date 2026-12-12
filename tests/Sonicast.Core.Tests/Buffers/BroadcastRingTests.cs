using Sonicast.Core.Buffers;

namespace Sonicast.Core.Tests.Buffers;

public class BroadcastRingTests
{
    [Theory]
    [InlineData(0, 100)]
    [InlineData(-1, 100)]
    [InlineData(2, 1)]
    [InlineData(2, 0)]
    [InlineData(2, -5)]
    [InlineData(1 << 20, 1 << 20)]
    public void Constructor_RejectsInvalidArguments(int channels, int capacity)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BroadcastRing(channels, capacity));
    }

    [Fact]
    public void Constructor_ExposesShape()
    {
        var ring = new BroadcastRing(2, 1000);
        Assert.Equal(2, ring.Channels);
        Assert.Equal(1000, ring.CapacityFrames);
        Assert.Equal(125, ring.OverrunGuardFrames);
        Assert.Equal(875, ring.MaxTargetLatencyFrames);
        Assert.Equal(0, ring.FramesWritten);
    }

    [Fact]
    public void CreateReader_ValidatesTarget()
    {
        var ring = new BroadcastRing(2, 1000);
        Assert.Throws<ArgumentOutOfRangeException>(() => ring.CreateReader(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ring.CreateReader(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ring.CreateReader(876));
        Assert.Throws<ArgumentOutOfRangeException>(() => ring.CreateReader(1000));
        Assert.Equal(875, ring.CreateReader(875).TargetLatencyFrames);
    }

    [Fact]
    public void Write_And_Read_RejectMisalignedLengths()
    {
        var ring = new BroadcastRing(2, 100);
        var reader = ring.CreateReader(10);
        Assert.Throws<ArgumentException>(() => ring.Write(new float[3]));
        Assert.Throws<ArgumentException>(() => reader.Read(new float[5]));
        Assert.Equal(0, ring.FramesWritten);
    }

    [Fact]
    public void EmptyWriteAndRead_AreNoOps()
    {
        var ring = new BroadcastRing(2, 100);
        var reader = ring.CreateReader(10);
        ring.Write(ReadOnlySpan<float>.Empty);
        Assert.Equal(0, reader.Read(Span<float>.Empty));
        Assert.Equal(0, ring.FramesWritten);
        Assert.Equal(0, reader.SilenceFrames);
    }

    [Theory]
    [InlineData(7, 7)]
    [InlineData(10, 10)]
    [InlineData(13, 13)]
    public void Wraparound_DeliversExactRampOverManyLaps(int writeFrames, int readFrames)
    {
        const int capacity = 64; // guard 8, max target 56
        var ring = new BroadcastRing(Ramp.Channels, capacity);
        var reader = ring.CreateReader(20);
        var dest = new float[readFrames * Ramp.Channels];
        long written = 0;
        long? expectedNext = null;

        for (int step = 0; step < 1000; step++)
        {
            ring.Write(Ramp.Create(written, writeFrames));
            written += writeFrames;

            int real = reader.Read(dest);
            if (real > 0)
            {
                expectedNext ??= ring.FramesWritten - 20;
                Ramp.AssertRamp(dest, expectedNext.Value, real);
                expectedNext += real;
            }

            Ramp.AssertSilent(dest.AsSpan(real * Ramp.Channels));
        }

        Assert.True(written > 100 * capacity);
        Assert.Equal(0, reader.UnderrunCount);
        Assert.Equal(0, reader.OverrunCount);
        Assert.Equal(0, reader.DroppedFrames);
        Assert.True(reader.FramesRead > 900 * readFrames);
    }

    [Fact]
    public void MultipleReaders_AtDifferentSpeeds_EachGetTheContiguousRamp()
    {
        var ring = new BroadcastRing(Ramp.Channels, 1024);
        var fast = ring.CreateReader(64);
        var slow = ring.CreateReader(64);
        var fastDest = new float[16 * Ramp.Channels];
        var slowDest = new float[48 * Ramp.Channels];
        long written = 0;
        long fastNext = -1;
        long slowNext = -1;

        for (int step = 0; step < 3000; step++)
        {
            ring.Write(Ramp.Create(written, 16));
            written += 16;

            int real = fast.Read(fastDest);
            if (real > 0)
            {
                if (fastNext < 0)
                {
                    fastNext = written - 64;
                }

                Ramp.AssertRamp(fastDest, fastNext, real);
                fastNext += real;
            }

            if (step % 3 == 2)
            {
                real = slow.Read(slowDest);
                if (real > 0)
                {
                    if (slowNext < 0)
                    {
                        slowNext = written - 64;
                    }

                    Ramp.AssertRamp(slowDest, slowNext, real);
                    slowNext += real;
                }
            }
        }

        foreach (var r in new[] { fast, slow })
        {
            Assert.Equal(0, r.UnderrunCount);
            Assert.Equal(0, r.OverrunCount);
            Assert.True(r.FramesRead > 40_000);
        }
    }

    [Fact]
    public void Priming_NewReaderIgnoresHistory_AndStartsAtTargetLatency()
    {
        var ring = new BroadcastRing(Ramp.Channels, 1000);
        ring.Write(Ramp.Create(0, 500));
        var reader = ring.CreateReader(20);
        var dest = new float[10 * Ramp.Channels];

        Assert.Equal(0, reader.AvailableFrames);
        Assert.False(reader.IsPlaying);
        Assert.Equal(0, reader.Read(dest));
        Ramp.AssertSilent(dest);

        ring.Write(Ramp.Create(500, 15));
        Assert.Equal(15, reader.AvailableFrames);
        Assert.Equal(0, reader.Read(dest));

        ring.Write(Ramp.Create(515, 25)); // available 40 >= 20 -> start at 540 - 20 = 520
        Assert.Equal(10, reader.Read(dest));
        Ramp.AssertRamp(dest, 520, 10);
        Assert.True(reader.IsPlaying);
        Assert.Equal(20, reader.PrimingSkippedFrames);
        Assert.Equal(20, reader.SilenceFrames);
        Assert.Equal(10, reader.FramesRead);
        Assert.Equal(10, reader.AvailableFrames);
        Assert.Equal(0, reader.UnderrunCount);
    }

    [Fact]
    public void Underrun_CountsOneEventPerStarvationEpisode()
    {
        var ring = new BroadcastRing(Ramp.Channels, 1000);
        var reader = ring.CreateReader(100);
        var dest = new float[50 * Ramp.Channels];

        ring.Write(Ramp.Create(0, 100));
        Assert.Equal(50, reader.Read(dest));
        Ramp.AssertRamp(dest, 0, 50);
        Assert.Equal(50, reader.Read(dest)); // exactly enough: no underrun
        Ramp.AssertRamp(dest, 50, 50);
        Assert.Equal(0, reader.UnderrunCount);

        ring.Write(Ramp.Create(100, 30));
        Assert.Equal(30, reader.Read(dest)); // partial: deliver 30, zero 20, underrun
        Ramp.AssertRamp(dest, 100, 30);
        Ramp.AssertSilent(dest.AsSpan(30 * Ramp.Channels));
        Assert.Equal(1, reader.UnderrunCount);
        Assert.False(reader.IsPlaying);

        // Long source silence (no packets): priming silence, counter must not spin.
        for (int i = 0; i < 100; i++)
        {
            Assert.Equal(0, reader.Read(dest));
        }

        Assert.Equal(1, reader.UnderrunCount);

        ring.Write(Ramp.Create(130, 60));
        Assert.Equal(0, reader.Read(dest)); // 60 < 100: still priming
        ring.Write(Ramp.Create(190, 60)); // available 120 -> start at 250 - 100 = 150
        Assert.Equal(50, reader.Read(dest));
        Ramp.AssertRamp(dest, 150, 50);

        // Second starvation episode.
        Assert.Equal(50, reader.Read(dest));
        Assert.Equal(0, reader.Read(dest));
        Assert.Equal(2, reader.UnderrunCount);

        Assert.Equal(0, reader.OverrunCount);
        Assert.Equal(230, reader.FramesRead);
        Assert.Equal(20 + (100 * 50) + 50 + 50, reader.SilenceFrames);
        Assert.Equal(20, reader.PrimingSkippedFrames);
    }

    [Fact]
    public void Overrun_LappedReaderResynchronises_WithExactDroppedFrames()
    {
        var ring = new BroadcastRing(Ramp.Channels, 1000); // guard 125, max lag 875
        var reader = ring.CreateReader(100);
        var dest = new float[10 * Ramp.Channels];

        ring.Write(Ramp.Create(0, 100));
        Assert.Equal(10, reader.Read(dest));
        Ramp.AssertRamp(dest, 0, 10); // position 10

        ring.Write(Ramp.Create(100, 775)); // lag 865 <= 875: no overrun
        Assert.Equal(10, reader.Read(dest));
        Ramp.AssertRamp(dest, 10, 10); // position 20, lag 855
        Assert.Equal(0, reader.OverrunCount);

        ring.Write(Ramp.Create(875, 125)); // written 1000, lag 980 > 875 -> jump to 900
        Assert.Equal(10, reader.Read(dest));
        Ramp.AssertRamp(dest, 900, 10);
        Assert.Equal(1, reader.OverrunCount);
        Assert.Equal(880, reader.DroppedFrames);
        Assert.Equal(0, reader.UnderrunCount);
        Assert.Equal(90, reader.AvailableFrames);

        // Lapped by more than a full capacity.
        ring.Write(Ramp.Create(1000, 2500));
        Assert.Equal(1000, reader.AvailableFrames); // clamped
        Assert.Equal(10, reader.Read(dest));
        Ramp.AssertRamp(dest, 3400, 10);
        Assert.Equal(2, reader.OverrunCount);
        Assert.Equal(880 + (3400 - 910), reader.DroppedFrames);
        Assert.Equal(40, reader.FramesRead);
    }

    [Fact]
    public void StalledReader_DoesNotAffectFastReaderOrWriter()
    {
        var ring = new BroadcastRing(Ramp.Channels, 256);
        var fast = ring.CreateReader(32);
        var stalled = ring.CreateReader(32);
        var dest = new float[16 * Ramp.Channels];
        long written = 0;
        long next = -1;

        Assert.Equal(0, stalled.Read(dest)); // primes nothing, then stalls
        for (int step = 0; step < 500; step++)
        {
            ring.Write(Ramp.Create(written, 16));
            written += 16;
            int real = fast.Read(dest);
            if (real > 0)
            {
                if (next < 0)
                {
                    next = written - 32;
                }

                Ramp.AssertRamp(dest, next, real);
                next += real;
            }
        }

        Assert.Equal(written, ring.FramesWritten);
        Assert.Equal(0, fast.OverrunCount);
        Assert.Equal(0, fast.UnderrunCount);

        // The stalled reader is still priming; it restarts at the newest audio without counting an overrun.
        Assert.Equal(16, stalled.Read(dest));
        Ramp.AssertRamp(dest, written - 32, 16);
        Assert.Equal(0, stalled.OverrunCount);
        Assert.Equal(written - 32, stalled.PrimingSkippedFrames);

        // Now playing; stall again for many laps -> overrun with exact accounting.
        long before = written - 16;
        for (int step = 0; step < 100; step++)
        {
            ring.Write(Ramp.Create(written, 16));
            written += 16;
        }

        Assert.Equal(16, stalled.Read(dest));
        Ramp.AssertRamp(dest, written - 32, 16);
        Assert.Equal(1, stalled.OverrunCount);
        Assert.Equal(written - 32 - before, stalled.DroppedFrames);
    }

    [Fact]
    public void WriteLargerThanCapacity_KeepsNewestFrames()
    {
        var ring = new BroadcastRing(Ramp.Channels, 100); // guard 12
        var reader = ring.CreateReader(50);
        var dest = new float[50 * Ramp.Channels];

        ring.Write(Ramp.Create(0, 250));
        Assert.Equal(250, ring.FramesWritten);
        Assert.Equal(100, reader.AvailableFrames);
        Assert.Equal(50, reader.Read(dest));
        Ramp.AssertRamp(dest, 200, 50);
        Assert.Equal(200, reader.PrimingSkippedFrames);

        // Playing reader lapped by an oversized write: resynchronised to the newest audio.
        ring.Write(Ramp.Create(250, 330));
        Assert.Equal(50, reader.Read(dest));
        Ramp.AssertRamp(dest, 530, 50);
        Assert.Equal(1, reader.OverrunCount);
        Assert.Equal(530 - 250, reader.DroppedFrames);
    }

    [Fact]
    public void ReadAndWrite_DoNotAllocate_AfterWarmUp()
    {
        var ring = new BroadcastRing(Ramp.Channels, 512);
        var readers = new[] { ring.CreateReader(64), ring.CreateReader(128), ring.CreateReader(400) };
        var chunk = Ramp.Create(0, 48);
        var big = Ramp.Create(0, 700);
        var dest = new float[32 * Ramp.Channels];

        void Exercise(int iterations)
        {
            for (int i = 0; i < iterations; i++)
            {
                ring.Write(chunk);
                readers[0].Read(dest);
                if (i % 2 == 0)
                {
                    readers[1].Read(dest);
                }

                if (i % 50 == 0)
                {
                    ring.Write(big); // forces overruns
                }

                if (i % 7 == 0)
                {
                    for (int k = 0; k < 20; k++)
                    {
                        readers[2].Read(dest); // 640 frames requested vs 336 written: forces underruns
                    }
                }

                _ = readers[i % 3].AvailableFrames;
                _ = readers[i % 3].DroppedFrames;
                _ = ring.FramesWritten;
            }
        }

        Exercise(200);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Exercise(5000);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.True(readers[0].OverrunCount > 0);
        Assert.True(readers[2].UnderrunCount > 0);
    }
}
