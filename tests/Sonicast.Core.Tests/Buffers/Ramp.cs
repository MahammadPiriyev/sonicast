namespace Sonicast.Core.Tests.Buffers;

/// <summary>
/// Stereo test signal: global frame k carries L = k + 1 and R = -(k + 1). Values are exact in float32 while
/// k + 1 &lt; 2^24, and never 0, so real audio is distinguishable from silence.
/// </summary>
internal static class Ramp
{
    public const int Channels = 2;

    public static void Fill(Span<float> interleaved, long firstFrame)
    {
        int frames = interleaved.Length / Channels;
        for (int i = 0; i < frames; i++)
        {
            float v = firstFrame + i + 1;
            interleaved[2 * i] = v;
            interleaved[(2 * i) + 1] = -v;
        }
    }

    public static float[] Create(long firstFrame, int frames)
    {
        var data = new float[frames * Channels];
        Fill(data, firstFrame);
        return data;
    }

    /// <summary>Asserts the first <paramref name="frames"/> frames are the ramp starting at global frame <paramref name="firstFrame"/>.</summary>
    public static void AssertRamp(ReadOnlySpan<float> interleaved, long firstFrame, int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            float expected = firstFrame + i + 1;
            Assert.Equal(expected, interleaved[2 * i]);
            Assert.Equal(-expected, interleaved[(2 * i) + 1]);
        }
    }

    public static void AssertSilent(ReadOnlySpan<float> interleaved)
    {
        foreach (float v in interleaved)
        {
            Assert.Equal(0f, v);
        }
    }
}
