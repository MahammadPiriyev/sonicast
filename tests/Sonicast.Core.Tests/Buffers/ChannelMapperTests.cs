using Sonicast.Core.Buffers;

namespace Sonicast.Core.Tests.Buffers;

public class ChannelMapperTests
{
    private const int Mask51 = 0x3F;   // FL FR FC LFE BL BR
    private const int Mask71 = 0x63F;  // FL FR FC LFE BL BR SL SR

    private static readonly float[] Stereo = [0.1f, -0.2f, 0.3f, -0.4f];

    private static float[] Run(ChannelMapper mapper, float[] source, float gain = 1f)
    {
        int frames = source.Length / mapper.SourceChannels;
        var dest = new float[frames * mapper.DestinationChannels];
        dest.AsSpan().Fill(99f); // detect channels that are not written
        mapper.Map(source, dest, frames, gain);
        return dest;
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 0)]
    [InlineData(-1, 2)]
    public void Constructor_RejectsNonPositiveChannels(int src, int dst)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChannelMapper(src, dst, 0));
    }

    [Fact]
    public void IdenticalLayout_Copies()
    {
        Assert.Equal(Stereo, Run(new ChannelMapper(2, 2, 0x3), Stereo));
    }

    [Fact]
    public void StereoToMono_Averages()
    {
        float[] result = Run(new ChannelMapper(2, 1, 0x4), Stereo);
        Assert.Equal([(0.1f + -0.2f) / 2, (0.3f + -0.4f) / 2], result);
    }

    [Fact]
    public void MonoToStereo_Duplicates()
    {
        Assert.Equal([0.5f, 0.5f, -0.25f, -0.25f], Run(new ChannelMapper(1, 2, 0x3), [0.5f, -0.25f]));
    }

    [Fact]
    public void MonoToMono_Copies()
    {
        Assert.Equal([0.5f, -0.25f], Run(new ChannelMapper(1, 1, 0x4), [0.5f, -0.25f]));
    }

    [Theory]
    [InlineData(Mask51)]
    [InlineData(0)]
    public void StereoTo51_FrontOnly_OthersSilent(int mask)
    {
        float[] result = Run(new ChannelMapper(2, 6, mask), Stereo);
        Assert.Equal([0.1f, -0.2f, 0, 0, 0, 0, 0.3f, -0.4f, 0, 0, 0, 0], result);
    }

    [Fact]
    public void StereoTo71_FrontOnly_OthersSilent()
    {
        float[] result = Run(new ChannelMapper(2, 8, Mask71), Stereo);
        Assert.Equal([0.1f, -0.2f, 0, 0, 0, 0, 0, 0, 0.3f, -0.4f, 0, 0, 0, 0, 0, 0], result);
    }

    [Fact]
    public void MonoTo51_FeedsFrontLeftAndRight()
    {
        float[] result = Run(new ChannelMapper(1, 6, Mask51), [0.5f]);
        Assert.Equal([0.5f, 0.5f, 0, 0, 0, 0], result);
    }

    [Fact]
    public void Fallback_SixToStereo_TakesFirstChannels()
    {
        float[] result = Run(new ChannelMapper(6, 2, 0x3), [0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f]);
        Assert.Equal([0.1f, 0.2f], result);
    }

    [Fact]
    public void Fallback_FourToSix_ZeroFillsExtraChannels()
    {
        float[] result = Run(new ChannelMapper(4, 6, Mask51), [0.1f, 0.2f, 0.3f, 0.4f]);
        Assert.Equal([0.1f, 0.2f, 0.3f, 0.4f, 0, 0], result);
    }

    [Fact]
    public void Gain_IsApplied_AndOutputIsClamped()
    {
        float[] result = Run(new ChannelMapper(2, 2, 0x3), [0.25f, -0.25f, 0.5f, -0.75f, float.NaN, 3f], gain: 2f);
        Assert.Equal([0.5f, -0.5f, 1f, -1f, 0f, 1f], result);
    }

    [Fact]
    public void Clamp_AppliesToDownmixAnd51()
    {
        Assert.Equal([1f], Run(new ChannelMapper(2, 1, 0), [1f, 1f], gain: 4f));
        Assert.Equal([1f, -1f, 0, 0, 0, 0], Run(new ChannelMapper(2, 6, Mask51), [0.9f, -0.9f], gain: 10f));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-0.5f)]
    [InlineData(1.01f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void Constructor_RejectsInvalidPeakCeiling(float ceiling)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChannelMapper(2, 2, 0, ceiling));
    }

    [Fact]
    public void MinusOneDbfsCeiling_BoundsPeaksAndLeavesQuieterSamplesAlone()
    {
        var mapper = new ChannelMapper(2, 2, 0x3, ChannelMapper.MinusOneDbfs);
        float[] output = Run(mapper, [1f, -1f, 0.75f, -0.75f, 2f, -2f]);
        Assert.Equal(-1.0, 20 * Math.Log10(ChannelMapper.MinusOneDbfs), 5);
        Assert.Equal([ChannelMapper.MinusOneDbfs, -ChannelMapper.MinusOneDbfs,
            0.75f, -0.75f, ChannelMapper.MinusOneDbfs, -ChannelMapper.MinusOneDbfs], output);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(float.PositiveInfinity)]
    public void MalformedInput_BecomesSilenceWithoutMutingOtherChannels(float malformed)
    {
        Assert.Equal([0f, 0.5f, -0.5f, 0f],
            Run(new ChannelMapper(2, 2, 0), [malformed, 0.5f, -0.5f, malformed]));
        Assert.Equal([0.25f, -0.25f],
            Run(new ChannelMapper(2, 1, 0), [malformed, 0.5f, -0.5f, malformed]));
        Assert.Equal([0f, 0f],
            Run(new ChannelMapper(1, 2, 0), [malformed]));
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(0f)]
    public void InvalidOrZeroGain_MutesOnlyRequestedFrames(float gain)
    {
        float[] destination = [99f, 99f, 99f];
        new ChannelMapper(2, 1, 0).Map(Stereo, destination, 2, gain);
        Assert.Equal([0f, 0f, 99f], destination);
    }

    [Fact]
    public void Downmix_GainCanAttenuateExtremeFiniteSamplesBeforeTheyClip()
    {
        float gain = 0.25f / float.MaxValue;
        Assert.Equal([float.MaxValue * gain, 0f],
            Run(new ChannelMapper(2, 1, 0), [float.MaxValue, float.MaxValue, -float.MaxValue, float.MaxValue], gain));
    }

    [Fact]
    public void FiniteMultiplicationOverflow_SaturatesInsteadOfWrappingOrMuting()
    {
        var mapper = new ChannelMapper(2, 2, 0, ChannelMapper.MinusOneDbfs);
        Assert.Equal([ChannelMapper.MinusOneDbfs, -ChannelMapper.MinusOneDbfs],
            Run(mapper, [float.MaxValue, -float.MaxValue], gain: 2f));
    }

    [Fact]
    public void IdenticalLayout_SupportsInPlaceProcessing()
    {
        var mapper = new ChannelMapper(2, 2, 0x3, ChannelMapper.MinusOneDbfs);
        float[] samples = [2f, float.PositiveInfinity, -0.25f, 0.25f, 99f, 99f];
        Assert.True(mapper.SupportsInPlace);
        Assert.False(new ChannelMapper(2, 1, 0).SupportsInPlace);
        mapper.Map(samples, samples, 2, 0.5f);
        Assert.Equal([ChannelMapper.MinusOneDbfs, 0f, -0.125f, 0.125f, 99f, 99f], samples);
    }

    [Fact]
    public void Map_ValidatesLengths()
    {
        var mapper = new ChannelMapper(2, 6, Mask51);
        Assert.Throws<ArgumentException>(() => mapper.Map(new float[3], new float[12], 2, 1f));
        Assert.Throws<ArgumentException>(() => mapper.Map(new float[4], new float[11], 2, 1f));
        Assert.Throws<ArgumentOutOfRangeException>(() => mapper.Map(new float[4], new float[12], -1, 1f));
    }

    [Fact]
    public void Map_MapsOnlyRequestedFrames()
    {
        var dest = new float[12];
        dest.AsSpan().Fill(99f);
        new ChannelMapper(2, 6, Mask51).Map(Stereo, dest, 1, 1f);
        Assert.Equal([0.1f, -0.2f, 0, 0, 0, 0, 99f, 99f, 99f, 99f, 99f, 99f], dest);
    }

    [Fact]
    public void Map_DoesNotAllocate()
    {
        var mappers = new[]
        {
            new ChannelMapper(2, 2, 0x3),
            new ChannelMapper(2, 1, 0),
            new ChannelMapper(1, 2, 0),
            new ChannelMapper(2, 8, Mask71),
        };
        var source = new float[480 * 2];
        var dest = new float[480 * 8];
        foreach (var m in mappers)
        {
            m.Map(source, dest, 480, 0.8f);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
        {
            foreach (var m in mappers)
            {
                m.Map(source, dest, 480, 0.8f);
            }
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
