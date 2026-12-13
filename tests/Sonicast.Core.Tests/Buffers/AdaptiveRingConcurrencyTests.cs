using System.Diagnostics;
using Sonicast.Core.Buffers;

namespace Sonicast.Core.Tests.Buffers;

/// <summary>
/// One real writer thread and N concurrent <see cref="RingReader.ReadAdaptive"/> readers on a ramp signal
/// (frame k carries L = k + 1, R = -(k + 1)). The cubic interpolation of a linear ramp is exact, so every real
/// output sample must equal one source position plus one, which makes a torn or mixed block, a rewind or a
/// read below the retained window directly observable. Seeds and frame counts are fixed.
/// </summary>
public sealed class AdaptiveRingConcurrencyTests(ITestOutputHelper output)
{
    private const int Capacity = 4096;
    private const int MaxChunk = 320;          // below the overrun guard (Capacity / 8 = 512)
    private const long TotalFrames = 400_000;  // ~98 ring wraps; float32 spacing stays below 0.0625 here
    private const long StallStart = 6_000;
    private const long StallSpan = 3L * Capacity;
    private const long WriterPauseAt = 200_000;
    private const double RampTolerance = 0.1;

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(16)]
    public void ConcurrentReadersSeeOnlySilenceOrContiguousMonotonicSourceWindows(int readerCount)
    {
        using var run = new Run(readerCount, seed: 1000 + readerCount, cancelAt: long.MaxValue);
        var elapsed = run.Execute();

        Assert.True(run.Completed, "writer or readers did not finish within the time bound");
        Assert.All(run.Failures, failure => Assert.Null(failure));
        Assert.True(run.Ring.FramesWritten >= TotalFrames);
        Assert.True(run.Ring.FramesWritten / Capacity >= 90, "the ring must wrap many times");

        long overruns = 0, underruns = 0, dropped = 0, reads = 0, silence = 0;
        for (int i = 0; i < readerCount; i++)
        {
            var reader = run.Readers[i];
            var stats = run.Stats[i];
            // Counter consistency: every requested frame is either real audio or counted silence.
            Assert.Equal(stats.Returned, reader.FramesRead);
            Assert.Equal(stats.Requested, reader.FramesRead + reader.SilenceFrames);
            Assert.True(reader.FramesRead > 0, $"reader {i} never received audio");
            Assert.True(stats.Continuous > 0, $"reader {i} never verified a continuous stretch");
            Assert.True(reader.DroppedFrames >= 0 && reader.PrimingSkippedFrames >= 0);
            Assert.True(reader.NextReadPositionFrames <= run.Ring.FramesWritten + 1e-9);
            overruns += reader.OverrunCount;
            underruns += reader.UnderrunCount;
            dropped += reader.DroppedFrames;
            reads += reader.FramesRead;
            silence += reader.SilenceFrames;
        }

        // Forced overrun: reader 0 was stalled for three ring lengths and must have been resynchronised.
        var stalled = run.Readers[0];
        Assert.True(stalled.OverrunCount >= 1, "stalled reader was not lapped");
        Assert.True(stalled.DroppedFrames > Capacity, "overrun recovery must account for the skipped frames");
        // Forced underrun: the writer paused until every reader had starved once.
        Assert.All(run.Readers, reader => Assert.True(reader.UnderrunCount >= 1));

        output.WriteLine($"SIMULATED (real threads) readers={readerCount} frames_written={run.Ring.FramesWritten} " +
            $"wraps={run.Ring.FramesWritten / Capacity} real_frames={reads} silence_frames={silence} " +
            $"overruns={overruns} underruns={underruns} dropped={dropped} elapsed_ms={elapsed.TotalMilliseconds:F0}");
    }

    [Theory]
    [InlineData(4)]
    [InlineData(16)]
    public void CancellationMidStreamStopsEveryThreadAndLeavesCountersConsistent(int readerCount)
    {
        using var run = new Run(readerCount, seed: 77 + readerCount, cancelAt: 60_000);
        var elapsed = run.Execute();

        Assert.True(run.Completed, "threads did not exit after cancellation");
        Assert.All(run.Failures, failure => Assert.Null(failure));
        Assert.InRange(run.Ring.FramesWritten, 60_000, TotalFrames - 1);
        for (int i = 0; i < readerCount; i++)
        {
            var reader = run.Readers[i];
            var stats = run.Stats[i];
            Assert.Equal(stats.Returned, reader.FramesRead);
            Assert.Equal(stats.Requested, reader.FramesRead + reader.SilenceFrames);
        }

        // A reader remains usable after the session stops: one more read is still a prefix of real frames.
        var tail = new float[64 * Ramp.Channels];
        int real = run.Readers[^1].ReadAdaptive(tail, 1.0);
        Ramp.AssertSilent(tail.AsSpan(real * Ramp.Channels));
        output.WriteLine($"SIMULATED (real threads) cancel at ~60000 frames, readers={readerCount}, " +
            $"stopped_after_ms={elapsed.TotalMilliseconds:F0}");
    }

    /// <summary>Overrun and underrun bookkeeping without threads: the exact retained window and exact frame counts.</summary>
    [Fact]
    public void WrapAroundWithRandomRatiosKeepsFrameContinuityInASingleThread()
    {
        var ring = new BroadcastRing(Ramp.Channels, 1024);
        var reader = ring.CreateReader(300);
        var random = new Random(5);
        var input = new float[100 * Ramp.Channels];
        var output = new float[100 * Ramp.Channels];
        long written = 0;
        double last = 0;
        long requested = 0;
        bool lastFull = false;
        for (int block = 0; block < 7_000; block++)
        {
            int chunk = 1 + random.Next(100);
            Ramp.Fill(input.AsSpan(0, chunk * Ramp.Channels), written);
            ring.Write(input.AsSpan(0, chunk * Ramp.Channels));
            written += chunk;
            int request = 1 + random.Next(100);
            double ratio = 0.99 + (random.NextDouble() * 0.02);
            long underrunsBefore = reader.UnderrunCount;
            long overrunsBefore = reader.OverrunCount;
            long skippedBefore = reader.PrimingSkippedFrames;
            int real = reader.ReadAdaptive(output.AsSpan(0, request * Ramp.Channels), ratio);
            requested += request;
            for (int f = 0; f < real; f++)
            {
                double value = output[2 * f];
                Assert.Equal(-value, output[(2 * f) + 1]);
                Assert.True(value <= written + 1e-6);
                bool jumped = f == 0 && (!lastFull ||reader.UnderrunCount != underrunsBefore || reader.OverrunCount != overrunsBefore ||
                    reader.PrimingSkippedFrames != skippedBefore);
                if (last > 0 && !jumped)
                {
                    Assert.InRange(value - last, 0.99 - 0.07, 1.01 + 0.07);
                }
                else
                {
                    Assert.True(value > last, "an interruption may skip forward but never rewind");
                }

                last = value;
            }

            Ramp.AssertSilent(output.AsSpan(real * Ramp.Channels, (request - real) * Ramp.Channels));
            lastFull = real == request;
        }

        Assert.Equal(requested, reader.FramesRead + reader.SilenceFrames);
        Assert.True(written / 1024 > 100);
    }

    private sealed class ReaderStats
    {
        public long Requested;
        public long Returned;
        public long Continuous;
    }

    private sealed class Run : IDisposable
    {
        private readonly int _seed;
        private readonly long _cancelAt;
        private readonly CancellationTokenSource _cancel = new();
        private readonly int[] _stalled;
        private readonly long[] _underrunsAtPause;
        private int _writerDone;

        public Run(int readerCount, int seed, long cancelAt)
        {
            _seed = seed;
            _cancelAt = cancelAt;
            Ring = new BroadcastRing(Ramp.Channels, Capacity);
            Readers = new RingReader[readerCount];
            for (int i = 0; i < readerCount; i++)
            {
                // Targets differ per reader but stay above request size plus writer chunk.
                Readers[i] = Ring.CreateReader(900 + (i * 97 % 900));
            }

            Failures = new string?[readerCount];
            Stats = new ReaderStats[readerCount];
            for (int i = 0; i < readerCount; i++)
            {
                Stats[i] = new ReaderStats();
            }

            _stalled = new int[readerCount];
            _underrunsAtPause = new long[readerCount];
        }

        public void Dispose() => _cancel.Dispose();

        public BroadcastRing Ring { get; }

        public RingReader[] Readers { get; }

        public string?[] Failures { get; }

        public ReaderStats[] Stats { get; }

        public bool Completed { get; private set; }

        public TimeSpan Execute()
        {
            var threads = new List<Thread>();
            for (int i = 0; i < Readers.Length; i++)
            {
                int id = i;
                threads.Add(new Thread(() => ReaderLoop(id)) { IsBackground = true, Name = $"adaptive-reader-{i}" });
            }

            var writer = new Thread(WriterLoop) { IsBackground = true, Name = "adaptive-writer" };
            threads.Add(writer);
            var sw = Stopwatch.StartNew();
            foreach (var thread in threads)
            {
                thread.Start();
            }

            var deadline = TimeSpan.FromSeconds(40);
            bool all = true;
            foreach (var thread in threads)
            {
                var remaining = deadline - sw.Elapsed;
                all &= thread.Join(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
            }

            if (!all)
            {
                _cancel.Cancel();
            }

            Completed = all;
            return sw.Elapsed;
        }

        private void WriterLoop()
        {
            var random = new Random(_seed);
            var chunk = new float[MaxChunk * Ramp.Channels];
            long written = 0;
            long burstEnd = 0;
            bool paused = false;
            var token = _cancel.Token;
            while (written < TotalFrames && !token.IsCancellationRequested)
            {
                if (written >= _cancelAt)
                {
                    _cancel.Cancel();
                    break;
                }

                if (!paused && written >= WriterPauseAt)
                {
                    paused = true;
                    PauseUntilEveryReaderStarves(token);
                    continue;
                }

                // Unpaced bursts lap slow readers occasionally; otherwise the writer stays near the slowest reader.
                if (written >= burstEnd && written % 50_000 < MaxChunk)
                {
                    burstEnd = written + 6_000;
                }

                if (written >= burstEnd)
                {
                    WaitForSlowestReader(written, token);
                }

                int frames = 1 + random.Next(MaxChunk);
                var span = chunk.AsSpan(0, frames * Ramp.Channels);
                Ramp.Fill(span, written);
                Ring.Write(span);
                written += frames;
                Thread.Yield();
            }

            Volatile.Write(ref _writerDone, 1);
        }

        private void PauseUntilEveryReaderStarves(CancellationToken token)
        {
            for (int i = 0; i < Readers.Length; i++)
            {
                _underrunsAtPause[i] = Readers[i].UnderrunCount;
            }

            // The writer produces nothing, so each playing reader drains the ring and must report an underrun.
            var sw = Stopwatch.StartNew();
            while (!token.IsCancellationRequested && sw.Elapsed < TimeSpan.FromSeconds(15))
            {
                bool starved = true;
                for (int i = 0; i < Readers.Length; i++)
                {
                    starved &= Readers[i].UnderrunCount > _underrunsAtPause[i] || !Readers[i].IsPlaying;
                }

                if (starved)
                {
                    return;
                }

                Thread.Yield();
            }
        }

        private void WaitForSlowestReader(long written, CancellationToken token)
        {
            var sw = Stopwatch.StartNew();
            while (!token.IsCancellationRequested && sw.Elapsed < TimeSpan.FromSeconds(10))
            {
                double slowest = double.MaxValue;
                for (int i = 0; i < Readers.Length; i++)
                {
                    if (Volatile.Read(ref _stalled[i]) == 0)
                    {
                        slowest = Math.Min(slowest, Readers[i].NextReadPositionFrames);
                    }
                }

                if (slowest == double.MaxValue || written - slowest <= 1800)
                {
                    return;
                }

                Thread.Yield();
            }
        }

        private void ReaderLoop(int id)
        {
            var reader = Readers[id];
            var stats = Stats[id];
            var random = new Random(_seed * 31 + id);
            var buffer = new float[MaxChunk * Ramp.Channels];
            var token = _cancel.Token;
            double last = 0;
            bool lastCallFull = false;
            bool stallDone = id != 0;
            try
            {
                while (Volatile.Read(ref _writerDone) == 0 && !token.IsCancellationRequested)
                {
                    if (!stallDone && reader.IsPlaying && Ring.FramesWritten >= StallStart)
                    {
                        stallDone = true;
                        Volatile.Write(ref _stalled[id], 1);
                        long resumeAt = Ring.FramesWritten + StallSpan;
                        while (Ring.FramesWritten < resumeAt && !token.IsCancellationRequested &&
                            Volatile.Read(ref _writerDone) == 0)
                        {
                            Thread.Yield();
                        }

                        Volatile.Write(ref _stalled[id], 0);
                        lastCallFull = false;
                    }

                    int request = 1 + random.Next(MaxChunk);
                    var span = buffer.AsSpan(0, request * Ramp.Channels);
                    double ratio = RandomRatio(random);
                    long writtenBefore = Ring.FramesWritten;
                    long underruns = reader.UnderrunCount;
                    long overruns = reader.OverrunCount;
                    long skipped = reader.PrimingSkippedFrames;
                    int real = reader.ReadAdaptive(span, ratio);
                    long writtenAfter = Ring.FramesWritten;
                    bool interrupted = reader.UnderrunCount != underruns || reader.OverrunCount != overruns ||
                        reader.PrimingSkippedFrames != skipped;
                    stats.Requested += request;
                    stats.Returned += real;
                    if (real < 0 || real > request)
                    {
                        throw new InvalidOperationException($"reader {id}: returned {real} of {request}");
                    }

                    for (int f = 0; f < real; f++)
                    {
                        double value = span[2 * f];
                        if (span[(2 * f) + 1] != -value)
                        {
                            throw new InvalidOperationException($"reader {id}: mixed frame L={value} R={span[(2 * f) + 1]}");
                        }

                        if (value < 0.5 || value > writtenAfter + RampTolerance)
                        {
                            throw new InvalidOperationException($"reader {id}: value {value} outside the published range [1, {writtenAfter}]");
                        }

                        if (value < writtenBefore - Capacity)
                        {
                            throw new InvalidOperationException(
                                $"reader {id}: value {value} below the retained window (written before read {writtenBefore})");
                        }

                        bool mustContinue = f > 0 || (lastCallFull && !interrupted);
                        if (mustContinue)
                        {
                            double delta = value - last;
                            if (delta < 0.9 || delta > 1.1)
                            {
                                throw new InvalidOperationException(
                                    $"reader {id}: discontinuity {last} -> {value} (delta {delta:F4}) without an overrun, underrun or priming event");
                            }

                            stats.Continuous++;
                        }
                        else if (value <= last)
                        {
                            throw new InvalidOperationException($"reader {id}: rewind {last} -> {value}");
                        }

                        last = value;
                    }

                    for (int s = real * Ramp.Channels; s < span.Length; s++)
                    {
                        if (span[s] != 0)
                        {
                            throw new InvalidOperationException($"reader {id}: non-zero fill after {real} real frames");
                        }
                    }

                    lastCallFull = real == request;
                    if (real < request)
                    {
                        // Nothing left to read: give up the processor, or more readers than processors can
                        // starve the writer for longer than the time bound.
                        Thread.Sleep(1);
                    }
                    else if (id % 3 == 1)
                    {
                        Thread.SpinWait(30);
                    }
                    else
                    {
                        Thread.Yield();
                    }
                }
            }
            catch (Exception ex)
            {
                Failures[id] = ex.Message;
                _cancel.Cancel();
            }
        }

        private static double RandomRatio(Random random)
        {
            int kind = random.Next(40);
            return kind switch
            {
                0 => double.NaN,
                1 => double.PositiveInfinity,
                2 => -3,
                3 => 0.5,
                4 => 7,
                _ => 0.995 + (random.NextDouble() * 0.01),
            };
        }
    }
}
