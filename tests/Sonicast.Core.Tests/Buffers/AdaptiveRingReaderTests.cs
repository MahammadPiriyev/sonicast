using Sonicast.Core.Buffers;

namespace Sonicast.Core.Tests.Buffers;

public sealed class AdaptiveRingReaderTests
{
    [Theory]
    [InlineData(1.004)]
    [InlineData(0.996)]
    public void FractionalRampAcrossWrapMaintainsSourceTimeline(double ratio)
    {
        var ring = new BroadcastRing(2, 257);
        var reader = ring.CreateReader(75);
        var input = new float[24];
        var output = new float[24];
        var position = 0;
        double? next = null;
        for (var block = 0; block < 500; block++)
        {
            WriteRamp(ring, input, ref position);
            var count = reader.ReadAdaptive(output, ratio);
            if (count == 0)
            {
                Assert.Null(next);
                continue;
            }

            Assert.Equal(12, count);
            next ??= position - 75;
            for (var i = 0; i < 12; i++)
            {
                Assert.InRange(output[2 * i], next.Value - 0.002, next.Value + 0.002);
                Assert.InRange(output[(2 * i) + 1], -next.Value - 0.002, -next.Value + 0.002);
                next += ratio;
            }

            Assert.Equal(next.Value, reader.NextReadPositionFrames, 7);
        }

        Assert.Equal(0, reader.UnderrunCount);
        Assert.Equal(0, reader.OverrunCount);
    }

    [Fact]
    public void RateChangeRampsWithoutResettingFractionalPhase()
    {
        var ring = new BroadcastRing(1, 512);
        var reader = ring.CreateReader(150);
        var input = new float[150];
        for (var i = 0; i < input.Length; i++)
        {
            input[i] = i;
        }

        ring.Write(input);
        var output = new float[50];
        Assert.Equal(50, reader.ReadAdaptive(output, 1.004));
        Assert.Equal(50.2, reader.NextReadPositionFrames, 9);

        Assert.Equal(50, reader.ReadAdaptive(output, 0.996));
        Assert.Equal(50.2, output[0], 5);
        Assert.Equal(100.196, reader.NextReadPositionFrames, 8);
    }

    [Fact]
    public void AdaptiveReadsDoNotUseHistoryBeforeTheirPrimingBoundary()
    {
        var ring = new BroadcastRing(1, 64);
        ring.Write([1000, 1000, 1000]);
        var reader = ring.CreateReader(8);
        ring.Write([1, 1, 1, 1, 1, 1, 1, 1]);
        var output = new float[5];
        Assert.Equal(5, reader.ReadAdaptive(output, 0.995));
        Assert.All(output, sample => Assert.Equal(1f, sample, 6));
    }

    [Theory]
    [InlineData(double.NaN, 8.0)]
    [InlineData(double.PositiveInfinity, 8.0)]
    [InlineData(-100.0, 7.96)]
    [InlineData(100.0, 8.04)]
    public void NonFiniteOrExcessiveRatioCannotEscapeSupportedRange(double rate, double expected)
    {
        var ring = new BroadcastRing(1, 128);
        var reader = ring.CreateReader(64);
        ring.Write(new float[64]);
        Assert.Equal(8, reader.ReadAdaptive(new float[8], rate));
        Assert.Equal(expected, reader.NextReadPositionFrames, 8);
    }

    [Fact]
    public void NonFiniteSamplesDoNotPoisonOtherTapsOrChannels()
    {
        var ring = new BroadcastRing(2, 64);
        var reader = ring.CreateReader(16);
        var input = new float[32];
        for (var i = 0; i < input.Length; i += 2)
        {
            input[i] = i == 2 ? 1f : float.NaN;
            input[i + 1] = 0.25f;
        }

        ring.Write(input);
        var output = new float[16];
        Assert.Equal(8, reader.ReadAdaptive(output, 0.995));
        Assert.Equal(0f, output[0]);
        Assert.True(output[2] > 0.99f);
        for (var i = 0; i < output.Length; i += 2)
        {
            Assert.True(float.IsFinite(output[i]));
            Assert.Equal(0.25f, output[i + 1], 6);
        }
    }

    [Fact]
    public void LappedReaderReprimesAtItsOriginalTarget()
    {
        var ring = new BroadcastRing(1, 64);
        var reader = ring.CreateReader(20);
        var output = new float[16];
        ring.Write(new float[20]);
        Assert.Equal(16, reader.ReadAdaptive(output, 1.004));

        var burst = new float[100];
        for (var i = 0; i < burst.Length; i++)
        {
            burst[i] = i + 20;
        }

        ring.Write(burst);
        Assert.Equal(16, reader.ReadAdaptive(output, 1.004));
        Assert.Equal(100, output[0]);
        Assert.Equal(1, reader.OverrunCount);
        Assert.Equal(84, reader.DroppedFrames);
        Assert.Equal(116.064, reader.NextReadPositionFrames, 8);
    }

    [Fact]
    public void StarvedReaderZerosTailAndResetsPhaseWithoutCountingRepeatedStarvation()
    {
        var ring = new BroadcastRing(1, 64);
        var reader = ring.CreateReader(8);
        ring.Write([1, 2, 3, 4, 5, 6, 7, 8]);
        var output = new float[16];

        var real = reader.ReadAdaptive(output, 1.005);
        Assert.Equal(7, real); // The last fractional position would need an unpublished eighth-neighbor tap.
        Assert.DoesNotContain(0f, output[..real]);
        Assert.All(output[real..], sample => Assert.Equal(0, sample));
        Assert.Equal(8, reader.NextReadPositionFrames);
        Assert.Equal(1, reader.UnderrunCount);
        Assert.Equal(0, reader.ReadAdaptive(output, 1.005));
        Assert.Equal(1, reader.UnderrunCount);

        ring.Write([10, 11, 12, 13, 14, 15, 16, 17]);
        Assert.Equal(4, reader.ReadAdaptive(output.AsSpan(0, 4), 0.995));
        Assert.Equal(10f, output[0]);
        Assert.Equal(11f - 0.005f, output[1], 5);
    }

    [Fact]
    public void NewAdaptiveTargetDoesNotJumpCursorButAppliesToRecovery()
    {
        var ring = new BroadcastRing(1, 64);
        var reader = ring.CreateReader(8);
        reader.SetAdaptiveTargetLatencyFrames(12);
        Assert.Equal(8, reader.TargetLatencyFrames);
        Assert.Equal(12, reader.AdaptiveTargetLatencyFrames);
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.SetAdaptiveTargetLatencyFrames(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.SetAdaptiveTargetLatencyFrames(57));

        var output = new float[4];
        ring.Write(new float[11]);
        Assert.Equal(0, reader.ReadAdaptive(output, 1));
        ring.Write(new float[5]);
        Assert.Equal(4, reader.ReadAdaptive(output, 1));
        Assert.Equal(8, reader.NextReadPositionFrames);
        reader.SetAdaptiveTargetLatencyFrames(16);
        Assert.Equal(8, reader.NextReadPositionFrames);
        Assert.Equal(4, reader.ReadAdaptive(output, 1));
        Assert.Equal(12, reader.NextReadPositionFrames);
        ring.Write(new float[100]);
        Assert.Equal(4, reader.ReadAdaptive(output, 1));
        Assert.Equal(104, reader.NextReadPositionFrames);
        Assert.Equal(88, reader.DroppedFrames);
    }

    [Fact]
    public void CubicFractionalDelayHasLowerSineErrorThanLinearAtEightKilohertz()
    {
        const double angular = 2 * Math.PI * (8000.0 / 48_000);
        const double ratio = 1.003;
        var ring = new BroadcastRing(1, 2048);
        var reader = ring.CreateReader(1200);
        var input = new float[1200];
        for (int i = 0; i < input.Length; i++)
        {
            input[i] = (float)Math.Sin(i * angular);
        }

        ring.Write(input);
        var output = new float[1000];
        Assert.Equal(output.Length, reader.ReadAdaptive(output, ratio));
        double cubic = 0;
        double linear = 0;
        for (int i = 4; i < output.Length; i++)
        {
            var source = i * ratio;
            var floor = (int)source;
            var exact = Math.Sin(source * angular);
            var linearValue = input[floor] + ((input[floor + 1] - input[floor]) * (source - floor));
            cubic += Math.Pow(output[i] - exact, 2);
            linear += Math.Pow(linearValue - exact, 2);
        }

        Assert.True(Math.Sqrt(cubic / 996) < 0.014, $"cubic RMS {Math.Sqrt(cubic / 996):F6}");
        Assert.True(cubic < 0.05 * linear, $"cubic/linear squared error {cubic / linear:F6}");
    }

    [Fact]
    public void AdaptiveHotPathDoesNotAllocate()
    {
        var ring = new BroadcastRing(2, 8192);
        var reader = ring.CreateReader(2000);
        var input = new float[960];
        var output = new float[960];
        for (int i = 0; i < 100; i++)
        {
            ring.Write(input);
            reader.ReadAdaptive(output, 1.002);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 2000; i++)
        {
            ring.Write(input);
            reader.ReadAdaptive(output, 1.002);
        }

        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static void WriteRamp(BroadcastRing ring, float[] input, ref int position)
    {
        for (var i = 0; i < input.Length; i += 2)
        {
            input[i] = position;
            input[i + 1] = -position++;
        }

        ring.Write(input);
    }
}
