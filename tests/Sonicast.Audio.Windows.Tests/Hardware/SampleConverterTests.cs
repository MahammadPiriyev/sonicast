using Sonicast.Core.Audio;
using Sonicast.Audio.Windows;

namespace Sonicast.Audio.Windows.Tests.Hardware;

/// <summary>Deterministic converter tests (not hardware; lives here because of file ownership).</summary>
public sealed class SampleConverterTests
{
    [Fact]
    public void Pcm16_scales_to_unit_range()
    {
        byte[] src = [0x00, 0x80, 0x00, 0x00, 0xFF, 0x7F, 0x00, 0x40]; // -32768, 0, 32767, 16384
        var dst = new float[4];
        SampleConverter.ToFloat(src, 2, new AudioFormat(48000, 2, SampleType.Pcm, 16), dst);
        Assert.Equal(-1f, dst[0]);
        Assert.Equal(0f, dst[1]);
        Assert.Equal(32767f / 32768f, dst[2]);
        Assert.Equal(0.5f, dst[3]);
    }

    [Fact]
    public void Pcm24_sign_extends()
    {
        byte[] src = [0x00, 0x00, 0x80, 0x00, 0x00, 0x40]; // -8388608, 4194304
        var dst = new float[2];
        SampleConverter.ToFloat(src, 1, new AudioFormat(48000, 2, SampleType.Pcm, 24), dst);
        Assert.Equal(-1f, dst[0]);
        Assert.Equal(0.5f, dst[1]);
    }

    [Fact]
    public void Float32_is_copied()
    {
        float[] input = [0.25f, -0.5f];
        var dst = new float[2];
        SampleConverter.ToFloat(System.Runtime.InteropServices.MemoryMarshal.AsBytes<float>(input), 1, AudioFormat.Float32(48000, 2), dst);
        Assert.Equal(input, dst);
    }

    [Fact]
    public void Qpc_conversion_does_not_overflow()
    {
        // 30 days in 100-ns units.
        var ticks = WasapiFormats.Qpc100nsToStopwatchTicks(30UL * 24 * 3600 * 10_000_000UL);
        Assert.Equal(30L * 24 * 3600 * System.Diagnostics.Stopwatch.Frequency, ticks);
    }
}
