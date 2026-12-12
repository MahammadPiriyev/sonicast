// Most tests construct a ToneSource that is never started (no thread, no unmanaged resource) or whose constructor throws.
#pragma warning disable CA2000
using System.Diagnostics;
using Sonicast.Core.Audio;
using Sonicast.Core.Capture;
using Sonicast.Core.Tests.Fakes;

namespace Sonicast.Core.Tests.Capture;

public class ToneSourceTests
{
    private sealed class CountingWriter(int channels) : IFrameWriter
    {
        private long _frames;
        public int Channels { get; } = channels;
        public long Frames => Interlocked.Read(ref _frames);
        public void Write(ReadOnlySpan<float> interleaved) => Interlocked.Add(ref _frames, interleaved.Length / Channels);
    }

    private sealed class ThrowingWriter(int channels) : IFrameWriter
    {
        public int Channels { get; } = channels;
        public void Write(ReadOnlySpan<float> interleaved) => throw new InvalidOperationException("writer failed");
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-0.1f)]
    [InlineData(0.51f)]
    [InlineData(1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void Amplitude_OutOfRange_IsRejected(float amplitude) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ToneSource(440, amplitude));

    [Theory]
    [InlineData(0.0001f)]
    [InlineData(0.1f)]
    [InlineData(0.5f)]
    public void Amplitude_InRange_IsAccepted(float amplitude) => _ = new ToneSource(440, amplitude);

    [Theory]
    [InlineData(0.0)]
    [InlineData(19.9)]
    [InlineData(20001.0)]
    [InlineData(-440.0)]
    public void Frequency_OutOfRange_IsRejected(double frequency) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ToneSource(frequency));

    [Fact]
    public void Frequency_NaN_IsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ToneSource(double.NaN));

    [Theory]
    [InlineData(20.0)]
    [InlineData(20000.0)]
    public void Frequency_Boundaries_AreAccepted(double frequency) => _ = new ToneSource(frequency);

    [Fact]
    public void SampleRateAndChannels_AreValidated()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ToneSource(440, 0.1f, 7999));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ToneSource(440, 0.1f, 48000, 0));
    }

    [Fact]
    public void Format_IsCanonicalFloat32()
    {
        var tone = new ToneSource(440, 0.1f, 44100, 6);

        Assert.True(tone.Format.IsFloat32);
        Assert.Equal(44100, tone.Format.SampleRate);
        Assert.Equal(6, tone.Format.Channels);
        Assert.Contains("440", tone.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_IsDeterministic_AndIndependentOfBlockSplitting()
    {
        var a = new ToneSource(1000, 0.3f);
        var b = new ToneSource(1000, 0.3f);
        var whole = new float[2 * 4800];
        var parts = new float[2 * 4800];

        a.Generate(whole, 1234);
        b.Generate(parts.AsSpan(0, 2 * 1000), 1234);
        b.Generate(parts.AsSpan(2 * 1000), 1234 + 1000);

        Assert.Equal(whole, parts);
    }

    [Fact]
    public void Generate_StartsAtZeroWithFadeIn()
    {
        var tone = new ToneSource(1000, 0.4f);
        var buffer = new float[2 * 2400];

        tone.Generate(buffer, 0);

        Assert.Equal(0f, buffer[0]);
        Assert.Equal(0f, buffer[1]);
        // Fade-in ramps linearly over 50 ms (2400 frames at 48 kHz): the envelope bounds each sample.
        for (var n = 0; n < 2400; n++)
        {
            Assert.True(Math.Abs(buffer[n * 2]) <= (0.4f * n / 2400f) + 1e-6f, $"frame {n} exceeds fade envelope");
        }
    }

    [Theory]
    [InlineData(0.05f)]
    [InlineData(0.1f)]
    [InlineData(0.5f)]
    public void Peak_NeverExceedsAmplitude_AndReachesIt(float amplitude)
    {
        var tone = new ToneSource(440, amplitude);
        var buffer = new float[2 * 48000];

        tone.Generate(buffer, 0);

        var peak = buffer.Max(Math.Abs);
        Assert.True(peak <= amplitude, $"peak {peak} > amplitude {amplitude}");
        Assert.True(peak >= amplitude * 0.99f, $"peak {peak} never reached amplitude {amplitude}");
    }

    [Theory]
    [InlineData(440.0)]
    [InlineData(1234.5)]
    [InlineData(100.0)]
    public void Frequency_MatchesRequested_ByCountingUpwardZeroCrossings(double frequency)
    {
        var tone = new ToneSource(frequency, 0.3f);
        const int frames = 48000;   // exactly one second, after the fade-in
        var buffer = new float[2 * frames];

        tone.Generate(buffer, 10_000);

        var crossings = 0;
        for (var i = 1; i < frames; i++)
        {
            if (buffer[(i - 1) * 2] < 0f && buffer[i * 2] >= 0f)
            {
                crossings++;
            }
        }

        Assert.InRange(crossings, (int)Math.Floor(frequency) - 1, (int)Math.Ceiling(frequency) + 1);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(6)]
    public void AllChannels_AreIdentical(int channels)
    {
        var tone = new ToneSource(500, 0.2f, 48000, channels);
        var buffer = new float[channels * 1000];

        tone.Generate(buffer, 3000);

        for (var f = 0; f < 1000; f++)
        {
            for (var c = 1; c < channels; c++)
            {
                Assert.Equal(buffer[f * channels], buffer[(f * channels) + c]);
            }
        }
    }

    [Fact]
    public void StartStopDispose_AreIdempotent_AndStopReturnsPromptly()
    {
        var tone = new ToneSource();
        var writer = new CountingWriter(2);

        tone.Stop();                       // before Start: no-op
        tone.Start(writer);
        Poll.UntilOrFail(() => writer.Frames > 480 && tone.FramesProduced > 480, "tone to deliver frames");

        var sw = Stopwatch.StartNew();
        tone.Stop();
        sw.Stop();
        var afterStop = writer.Frames;
        tone.Stop();
        tone.Dispose();
        tone.Dispose();

        Assert.True(sw.ElapsedMilliseconds < 1000, $"Stop took {sw.ElapsedMilliseconds} ms");
        Assert.Null(tone.Fault);
        Assert.Equal(afterStop, writer.Frames);   // no writes after Stop returned
        Assert.Equal(afterStop, tone.FramesProduced);
    }

    [Fact]
    public void Produced_FramesTrackRealTime_WithinGenerousBounds()
    {
        var tone = new ToneSource();
        var writer = new CountingWriter(2);
        var sw = Stopwatch.StartNew();

        tone.Start(writer);
        Poll.UntilOrFail(() => tone.FramesProduced >= 24000, "0.5 s of audio");
        var elapsed = sw.Elapsed.TotalSeconds;
        tone.Stop();

        // Paced by QPC: 24000 frames cannot appear much faster than 0.5 s (plus the 10 ms lead).
        Assert.True(elapsed >= 0.4, $"tone ran ahead of real time: {elapsed:0.000} s for 24000 frames");
    }

    [Fact]
    public void Start_WithMismatchedWriterChannels_IsRejected()
    {
        var tone = new ToneSource(440, 0.1f, 48000, 2);

        Assert.Throws<ArgumentException>(() => tone.Start(new CountingWriter(6)));
        Assert.Throws<ArgumentNullException>(() => tone.Start(null!));
    }

    [Fact]
    public void Start_Twice_Throws()
    {
        using var tone = new ToneSource();
        tone.Start(new CountingWriter(2));

        Assert.Throws<InvalidOperationException>(() => tone.Start(new CountingWriter(2)));
    }

    [Fact]
    public void WriterException_IsReportedAsFault_NotThrown()
    {
        using var tone = new ToneSource();

        tone.Start(new ThrowingWriter(2));

        Poll.UntilOrFail(() => tone.Fault is not null, "fault to be reported");
        Assert.IsType<InvalidOperationException>(tone.Fault);
        tone.Stop();
    }

    private sealed class BlockRecorder(int channels) : IFrameWriter
    {
        private readonly List<int> _blocks = [];
        public int Channels { get; } = channels;
        public int[] Blocks { get { lock (_blocks) { return [.. _blocks]; } } }
        public void Write(ReadOnlySpan<float> interleaved) { lock (_blocks) { _blocks.Add(interleaved.Length / Channels); } }
    }

    private sealed class CountingTimer : IProducerTimer
    {
        public int Waits;
        public bool Disposed;
        public void WaitUntil(long timestamp) { Interlocked.Increment(ref Waits); new SleepProducerTimer().WaitUntil(timestamp); }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void Producer_WritesFixedTenMillisecondBlocksThroughItsTimer()
    {
        var timer = new CountingTimer();
        var writer = new BlockRecorder(2);
        var tone = new ToneSource(440, 0.01f, 48000, 2, null, null, () => timer);
        tone.Start(writer);
        Poll.UntilOrFail(() => writer.Blocks.Length >= 20, "blocks to be written");
        tone.Stop();

        Assert.All(writer.Blocks, frames => Assert.Equal(480, frames));
        Assert.True(timer.Waits > 0);
        Assert.True(timer.Disposed, "the source disposes the timer it created");
    }

    [Fact]
    public void Beep_IsSilentBetweenBeepsAndHasSmoothEdges()
    {
        const int rate = 48000;
        var tone = new ToneSource(1000, 0.1f, rate, 1, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(40), null);
        Assert.Equal(24000, tone.BeepPeriodFrames);
        var buffer = new float[rate * 2];
        tone.Generate(buffer, 0);

        // Beeps start half a period in: frames 12 000–13 920, 36 000–37 920, ...
        static bool InBeep(int n) => ((n + 12000) % 24000) < 1920;
        for (int n = 0; n < buffer.Length; n++)
        {
            if (!InBeep(n))
            {
                Assert.Equal(0f, buffer[n]);
            }
        }

        var beep = buffer.AsSpan(12000, 1920).ToArray();
        Assert.True(beep.Max(Math.Abs) > 0.09f, "full amplitude inside the beep");
        Assert.True(Math.Abs(beep[0]) < 1e-6f && Math.Abs(beep[^1]) < 0.001f, "raised-cosine edges, no step");
        for (int n = 1; n < 96; n++)
        {
            Assert.True(Math.Abs(beep[n]) <= 0.1f * Math.Sin(Math.PI * n / 192) + 1e-4f, $"edge ramp at {n}");
        }
    }

    [Fact]
    public void Beep_KeepsTheSamplesOfTheContinuousTone()
    {
        var continuous = new ToneSource(1000, 0.1f, 48000, 1);
        var beep = new ToneSource(1000, 0.1f, 48000, 1, TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(40), null);
        var a = new float[48000];
        var b = new float[48000];
        continuous.Generate(a, 48000);
        beep.Generate(b, 48000);
        // Inside the flat part of a beep (24 000 + 96 ... 24 000 + 1 824) the waveform is the continuous tone.
        for (int n = 24096; n < 25824; n++)
        {
            Assert.Equal(a[n], b[n]);
        }
    }

    [Theory]
    [InlineData(50, 10)]
    [InlineData(20000, 10)]
    [InlineData(1000, 2)]
    [InlineData(1000, 600)]
    [InlineData(200, 200)]
    public void Beep_OutOfRange_IsRejected(int intervalMs, int lengthMs) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ToneSource(1000, 0.1f, 48000, 2,
            TimeSpan.FromMilliseconds(intervalMs), TimeSpan.FromMilliseconds(lengthMs), null));

    [Fact]
    public void BeepLength_WithoutInterval_IsRejected() =>
        Assert.Throws<ArgumentException>(() => new ToneSource(1000, 0.1f, 48000, 2, null, TimeSpan.FromMilliseconds(40), null));
}
