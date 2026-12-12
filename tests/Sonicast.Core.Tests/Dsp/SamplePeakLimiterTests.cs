using Sonicast.Core.Buffers;
using Sonicast.Core.Dsp;

namespace Sonicast.Core.Tests.Dsp;

public sealed class SamplePeakLimiterTests
{
    private const int Rate = 48_000;
    private const float Ceiling = ChannelMapper.MinusOneDbfs;

    [Theory]
    [InlineData(48_000, 48, 1.0)]
    [InlineData(44_100, 44, 44 / 44.1)]
    [InlineData(96_000, 96, 1.0)]
    public void LookaheadIsAnExactFixedDelay(int rate, int frames, double milliseconds)
    {
        var limiter = new SamplePeakLimiter(2, rate, Ceiling);
        Assert.Equal(frames, limiter.LookaheadFrames);
        Assert.Equal(milliseconds, limiter.LatencyMilliseconds, 12);
    }

    [Fact]
    public void BelowCeilingIsBitExactAfterTheFixedDelay()
    {
        var random = new Random(11);
        const int channels = 2;
        var input = new float[Rate * channels];
        for (int i = 0; i < input.Length; i++)
        {
            input[i] = (float)((random.NextDouble() * 2) - 1) * Ceiling;
        }

        input[1000] = Ceiling;
        input[1001] = -Ceiling;
        input[2000] = -0f;
        var output = ProcessInRandomBlocks(new SamplePeakLimiter(channels, Rate, Ceiling), input, channels, seed: 5);
        int delay = 48 * channels;
        for (int i = 0; i < delay; i++)
        {
            Assert.Equal(0f, output[i]);
        }

        for (int i = delay; i < output.Length; i++)
        {
            Assert.Equal(BitConverter.SingleToInt32Bits(input[i - delay]), BitConverter.SingleToInt32Bits(output[i]));
        }
    }

    [Theory]
    [InlineData("random")]
    [InlineData("full-scale-square")]
    [InlineData("impulses")]
    [InlineData("extreme")]
    [InlineData("alternating-channels")]
    [InlineData("sub-bass-0dbfs")]
    [InlineData("falling-ramp")]
    public void SamplePeakNeverExceedsCeilingAndLimiterNotClampDoesTheWork(string kind)
    {
        const int channels = 2;
        var random = new Random(kind.Length);
        var input = new float[Rate / 2 * channels];
        for (int f = 0; f < input.Length / channels; f++)
        {
            for (int c = 0; c < channels; c++)
            {
                input[(f * channels) + c] = kind switch
                {
                    "random" => (float)(Gaussian(random) * 1.5),
                    "full-scale-square" => (f / 24) % 2 == 0 ? 1f : -1f,
                    "impulses" => f % 997 == 0 ? (c == 0 ? 4f : -2.5f) : 0.05f,
                    "extreme" => f % 3 == 0 ? float.MaxValue : -1e20f,
                    // Long monotonic runs above the ceiling: required gain rises every frame for far longer
                    // than the lookahead window (regression: sliding-minimum queue overflow).
                    "sub-bass-0dbfs" => (float)Math.Sin(2 * Math.PI * 40 * f / Rate),
                    "falling-ramp" => (float)(2.0 - (1.1 * (f % 500) / 500.0)),
                    _ => (f + c) % 2 == 0 ? 3f : 0.2f,
                };
            }
        }

        var limiter = new SamplePeakLimiter(channels, Rate, Ceiling);
        var frame = new float[channels];
        var history = new Queue<float[]>();
        for (int f = 0; f < input.Length / channels; f++)
        {
            input.AsSpan(f * channels, channels).CopyTo(frame);
            history.Enqueue((float[])frame.Clone());
            limiter.Process(frame, 1);
            if (history.Count > limiter.LookaheadFrames)
            {
                var delayed = history.Dequeue();
                for (int c = 0; c < channels; c++)
                {
                    Assert.InRange(Math.Abs(frame[c]), 0, Ceiling);
                    // The gain alone must satisfy the ceiling (the final clamp is only a safety net).
                    Assert.True(Math.Abs(delayed[c]) * limiter.CurrentGain <= Ceiling * (1 + 1e-12),
                        $"frame {f} channel {c}: {delayed[c]} x {limiter.CurrentGain}");
                }
            }
        }
    }

    [Fact]
    public void SuddenPeakIsReachedByALinearAttackWithoutOvershoot()
    {
        var limiter = new SamplePeakLimiter(1, Rate, Ceiling);
        int lookahead = limiter.LookaheadFrames;
        var input = new float[400];
        Array.Fill(input, 0.5f);
        for (int i = 200; i < input.Length; i++)
        {
            input[i] = 2f;
        }

        var gains = new double[input.Length];
        var output = new float[input.Length];
        for (int i = 0; i < input.Length; i++)
        {
            var frame = new[] { input[i] };
            limiter.Process(frame, 1);
            output[i] = frame[0];
            gains[i] = limiter.CurrentGain;
        }

        double target = Ceiling / 2.0;
        // The output of the first loud frame leaves the look-ahead exactly at the target gain.
        int firstLoudOut = 200 + lookahead;
        Assert.Equal(Ceiling, output[firstLoudOut]);
        Assert.Equal(target, gains[firstLoudOut], 12);
        // Gain was unity before the step entered and ramps linearly over L + 1 frames.
        Assert.Equal(1.0, gains[199]);
        double step = (1 - target) / (lookahead + 1);
        for (int i = 200; i <= firstLoudOut; i++)
        {
            Assert.Equal(1 - ((i - 199) * step), gains[i], 9);
        }

        for (int i = firstLoudOut; i < output.Length; i++)
        {
            Assert.Equal(Ceiling, output[i]);
        }
    }

    [Fact]
    public void ReleaseFollowsTheTimeConstantAndReturnsToBitExactUnity()
    {
        var limiter = new SamplePeakLimiter(1, Rate, Ceiling);
        int lookahead = limiter.LookaheadFrames;
        var signal = new float[Rate * 3];
        Array.Fill(signal, 0.1f);
        signal[1000] = 2f;
        var gains = new double[signal.Length];
        var frame = new float[1];
        for (int i = 0; i < signal.Length; i++)
        {
            frame[0] = signal[i];
            limiter.Process(frame, 1);
            gains[i] = limiter.CurrentGain;
        }

        double reduction = 1 - (Ceiling / 2.0);
        // The held requirement lifts once the peak leaves the L + 1 window; release then starts.
        int releaseStart = 1000 + lookahead + 1;
        Assert.Equal(1 - reduction, limiter.MinimumGain, 12);
        Assert.Equal(1 - reduction, gains[releaseStart - 1], 12);
        int tau = Rate / 10;
        double expectedAtTau = 1 - (reduction * Math.Exp(-1));
        // The box average lags the release envelope by about half a window; allow that and the discretization.
        Assert.InRange(gains[releaseStart + tau + (lookahead / 2)], expectedAtTau - 0.005, expectedAtTau + 0.005);
        Assert.InRange(gains[releaseStart + (tau / 2)], gains[releaseStart + (tau / 4)], gains[releaseStart + tau]);
        Assert.True(gains[releaseStart + (5 * tau)] > 1 - (reduction * Math.Exp(-4.9)));

        int unity = Array.FindIndex(gains, releaseStart, g => g == 1.0);
        Assert.InRange(unity, releaseStart + (13 * tau), releaseStart + (15 * tau));
        Assert.All(gains[unity..], g => Assert.Equal(1.0, g));
    }

    [Fact]
    public void ResetRestoresSilenceAndUnityGain()
    {
        var used = new SamplePeakLimiter(2, Rate, Ceiling);
        var loud = new float[960];
        Array.Fill(loud, 3f);
        used.Process(loud, 480);
        used.Reset();
        var fresh = new SamplePeakLimiter(2, Rate, Ceiling);
        var random = new Random(3);
        var a = new float[960];
        for (int i = 0; i < a.Length; i++)
        {
            a[i] = (float)(random.NextDouble() - 0.5);
        }

        var b = (float[])a.Clone();
        used.Process(a, 480);
        fresh.Process(b, 480);
        Assert.Equal(b, a);
        Assert.Equal(1.0, used.MinimumGain);
    }

    [Fact]
    public void NonFiniteSamplesBecomeSilenceWithoutAffectingGainOrOtherChannels()
    {
        var limiter = new SamplePeakLimiter(2, Rate, Ceiling);
        var input = new float[200];
        for (int f = 0; f < 100; f++)
        {
            input[2 * f] = f % 3 == 0 ? float.NaN : f % 3 == 1 ? float.PositiveInfinity : float.NegativeInfinity;
            input[(2 * f) + 1] = 0.25f;
        }

        var output = (float[])input.Clone();
        limiter.Process(output, 100);
        for (int f = 48; f < 100; f++)
        {
            Assert.Equal(0f, output[2 * f]);
            Assert.Equal(0.25f, output[(2 * f) + 1]);
        }

        Assert.Equal(1.0, limiter.MinimumGain);
    }

    [Fact]
    public void ProcessingIsAllocationFreeAfterConstruction()
    {
        var limiter = new SamplePeakLimiter(8, Rate, Ceiling);
        var block = new float[480 * 8];
        for (int i = 0; i < block.Length; i++)
        {
            block[i] = (float)Math.Sin(i * 0.01) * 1.7f;
        }

        limiter.Process(block, 480);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 2000; i++)
        {
            limiter.Process(block, 480);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void ConstructorRejectsInvalidSettings()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SamplePeakLimiter(0, Rate, Ceiling));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SamplePeakLimiter(2, 0, Ceiling));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SamplePeakLimiter(2, Rate, 1.5f));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SamplePeakLimiter(2, Rate, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SamplePeakLimiter(2, Rate, Ceiling, lookaheadMilliseconds: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SamplePeakLimiter(2, Rate, Ceiling, releaseMilliseconds: double.NaN));
        Assert.Throws<ArgumentException>(() => new SamplePeakLimiter(2, Rate, Ceiling).Process(new float[3], 2));
    }

    private static float[] ProcessInRandomBlocks(SamplePeakLimiter limiter, float[] input, int channels, int seed)
    {
        var output = (float[])input.Clone();
        var random = new Random(seed);
        int frames = input.Length / channels;
        int at = 0;
        while (at < frames)
        {
            int block = Math.Min(frames - at, random.Next(1, 700));
            limiter.Process(output.AsSpan(at * channels, block * channels), block);
            at += block;
        }

        return output;
    }

    private static double Gaussian(Random random) =>
        Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
}
