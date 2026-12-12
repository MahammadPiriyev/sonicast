using System.Diagnostics;
using Sonicast.Core.Buffers;

namespace Sonicast.Core.Tests.Buffers;

public class BroadcastRingConcurrencyTests
{
    private const int ReaderCount = 8;
    private const int Capacity = 4096;

    // Keep ramp values exact in float32 (< 2^24) with margin.
    private const long MaxFrames = (1L << 24) - (2 * Capacity);

    /// <summary>
    /// One unpaced writer laps eight readers of different request sizes and pacing. Every real frame a reader
    /// receives must belong to the ramp (L == -R, no torn frame), be contiguous within a call and strictly
    /// increasing across calls. A torn read or a memory-visibility bug breaks one of these invariants.
    /// </summary>
    [Fact]
    public void OneWriterManyReaders_NeverDeliverTornOrOutOfOrderFrames()
    {
        var ring = new BroadcastRing(Ramp.Channels, Capacity);
        var readers = new RingReader[ReaderCount];
        for (int i = 0; i < ReaderCount; i++)
        {
            readers[i] = ring.CreateReader(256 + (i * 128));
        }

        var failures = new string?[ReaderCount];
        var requested = new long[ReaderCount];
        int writerDone = 0;
        var budget = TimeSpan.FromSeconds(2);

        var readerThreads = new Thread[ReaderCount];
        for (int i = 0; i < ReaderCount; i++)
        {
            int id = i;
            readerThreads[i] = new Thread(() =>
            {
                try
                {
                    requested[id] = RunReader(readers[id], 32 + (id * 61), id, ref writerDone);
                }
                catch (Exception ex)
                {
                    failures[id] = ex.Message;
                }
            })
            { IsBackground = true, Name = $"stress-reader-{i}" };
        }

        var writer = new Thread(() =>
        {
            var chunk = new float[480 * Ramp.Channels];
            long written = 0;
            int step = 0;
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < budget && written + 480 < MaxFrames)
            {
                int frames = 1 + (step * 37 % 480); // varied chunk sizes, 1..480
                Span<float> span = chunk.AsSpan(0, frames * Ramp.Channels);
                Ramp.Fill(span, written);
                ring.Write(span);
                written += frames;
                step++;
                if ((step & 63) == 0)
                {
                    Thread.Yield();
                }
            }

            Volatile.Write(ref writerDone, 1);
        })
        { IsBackground = true, Name = "stress-writer" };

        foreach (var t in readerThreads)
        {
            t.Start();
        }

        writer.Start();

        Assert.True(writer.Join(TimeSpan.FromSeconds(10)), "writer did not finish");
        foreach (var t in readerThreads)
        {
            Assert.True(t.Join(TimeSpan.FromSeconds(10)), "reader did not finish");
        }

        for (int i = 0; i < ReaderCount; i++)
        {
            Assert.Null(failures[i]);
            var r = readers[i];
            Assert.Equal(requested[i], r.FramesRead + r.SilenceFrames);
            Assert.True(r.FramesRead > 0, $"reader {i} received no audio");
        }

        Assert.True(ring.FramesWritten > Capacity * 10L);
    }

    private static long RunReader(RingReader reader, int requestFrames, int id, ref int writerDone)
    {
        var dest = new float[requestFrames * Ramp.Channels];
        float last = 0;
        long requested = 0;
        int call = 0;
        while (Volatile.Read(ref writerDone) == 0)
        {
            int real = reader.Read(dest);
            requested += requestFrames;
            call++;

            for (int f = 0; f < real; f++)
            {
                float l = dest[2 * f];
                float r = dest[(2 * f) + 1];
                if (l <= 0 || r != -l)
                {
                    throw new InvalidOperationException($"reader {id}: torn frame L={l} R={r} at call {call}");
                }

                if (f == 0 ? l <= last : l != last + 1)
                {
                    throw new InvalidOperationException($"reader {id}: order violation {last} -> {l} at call {call}");
                }

                last = l;
            }

            for (int s = real * Ramp.Channels; s < dest.Length; s++)
            {
                if (dest[s] != 0)
                {
                    throw new InvalidOperationException($"reader {id}: non-zero silence at call {call}");
                }
            }

            // Mix pacing: some readers spin, some yield, some stall to get lapped.
            switch (id % 4)
            {
                case 1:
                    Thread.SpinWait(50);
                    break;
                case 2:
                    Thread.Yield();
                    break;
                case 3:
                    if (call % 200 == 0)
                    {
                        Thread.Sleep(1);
                    }

                    break;
            }
        }

        return requested;
    }
}
