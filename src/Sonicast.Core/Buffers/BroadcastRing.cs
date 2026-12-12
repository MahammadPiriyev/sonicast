using System.Diagnostics;
using Sonicast.Core.Audio;
using Sonicast.Core.Synchronization;

namespace Sonicast.Core.Buffers;

/// <summary>
/// Single-writer, multi-reader broadcast ring of interleaved float32 frames (D-014).
/// </summary>
/// <remarks>
/// <para><b>Memory.</b> The sample array (<c>channels * capacityFrames</c> floats) is allocated once in the
/// constructor and never grows. Positions are monotonic <see cref="long"/> frame counters; the slot of a
/// position is <c>position % CapacityFrames</c>. All operations are frame aligned.</para>
/// <para><b>Concurrency.</b> Exactly one producer thread calls <see cref="Write"/>. Any number of
/// <see cref="RingReader"/> instances (no cap, D-013) each have exactly one consumer thread. There are no
/// locks. The writer never waits for readers and does not know they exist, so a stalled reader can affect
/// neither the writer nor other readers.</para>
/// <para><b>Publication protocol (seqlock style).</b> For each write the producer (1) announces the end of the
/// region it is about to overwrite in a <i>reserved</i> counter with a full fence, (2) copies the samples,
/// (3) publishes <see cref="FramesWritten"/> with a release store. A reader acquires
/// <see cref="FramesWritten"/>, copies a region that lies below it, issues a full fence and then re-reads the
/// reserved counter. If any write that could have overwritten the copied region had started by then, the copy
/// is discarded and treated as an overrun. See <see cref="RingReader"/> for the reader policies.</para>
/// <para><b>Overrun guard.</b> A reader whose unread lag exceeds
/// <c>CapacityFrames - OverrunGuardFrames</c> is considered lapped and is resynchronised
/// (drop-oldest per reader). <see cref="OverrunGuardFrames"/> = <c>max(1, CapacityFrames / 8)</c>; it is the
/// headroom that keeps the region a reader copies out of the way of an in-flight writer chunk, so the
/// seqlock validation should practically never fail when writer chunks are smaller than the guard.</para>
/// <para><b>Oversized writes.</b> A write larger than <see cref="CapacityFrames"/> advances
/// <see cref="FramesWritten"/> by its full length but only the newest <see cref="CapacityFrames"/> frames are
/// stored; readers behind that point are resynchronised as overruns.</para>
/// </remarks>
public sealed class BroadcastRing : IFrameWriter
{
    // Preallocated once; owned by the ring. Written only by the producer thread.
    private readonly float[] _samples;

    // Release-published end of the stored, readable data (exclusive). Producer writes, readers acquire.
    private long _framesWritten;

    // End (exclusive) of the region the producer has started (or finished) overwriting. Always >= _framesWritten.
    private long _framesReserved;
    private long _lastCaptureTimestamp;

    // Owned; updated by the producer thread on every write, read by any thread. Null when no sample rate is known.
    private readonly StreamClockFilter? _captureClock;

    /// <summary>Creates a ring and preallocates all of its storage.</summary>
    /// <param name="channels">Interleaved channel count; must be positive.</param>
    /// <param name="capacityFrames">Capacity in frames; must be at least 2. Size it from the largest expected
    /// delay compensation (seconds, not milliseconds).</param>
    /// <exception cref="ArgumentOutOfRangeException">An argument is out of range or the total sample count
    /// overflows.</exception>
    public BroadcastRing(int channels, int capacityFrames)
        : this(channels, capacityFrames, 0)
    {
    }

    /// <summary>Creates a ring that also filters its capture publication timeline.</summary>
    /// <param name="channels">Interleaved channel count; must be positive.</param>
    /// <param name="capacityFrames">Capacity in frames; must be at least 2.</param>
    /// <param name="sampleRate">Nominal capture sample rate for <see cref="GetFilteredCaptureTimeline"/>; 0 disables
    /// the filter.</param>
    public BroadcastRing(int channels, int capacityFrames, int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacityFrames, 2);

        long totalSamples = (long)channels * capacityFrames;
        if (totalSamples > Array.MaxLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(capacityFrames), capacityFrames, "channels * capacityFrames exceeds the maximum array length.");
        }

        Channels = channels;
        CapacityFrames = capacityFrames;
        OverrunGuardFrames = Math.Max(1, capacityFrames / 8);
        _samples = new float[totalSamples];
        _captureClock = sampleRate > 0 ? new StreamClockFilter(sampleRate) : null;
    }

    /// <summary>Interleaved channel count.</summary>
    public int Channels { get; }

    /// <summary>Capacity in frames (fixed at construction).</summary>
    public int CapacityFrames { get; }

    /// <summary>
    /// Headroom, in frames, below <see cref="CapacityFrames"/> at which a reader is treated as lapped:
    /// <c>max(1, CapacityFrames / 8)</c>. The largest usable reader target latency is
    /// <c>CapacityFrames - OverrunGuardFrames</c>.
    /// </summary>
    public int OverrunGuardFrames { get; }

    /// <summary>Maximum target latency accepted by <see cref="CreateReader"/> (equals <see cref="OverrunThresholdFrames"/>).</summary>
    public int MaxTargetLatencyFrames => OverrunThresholdFrames;

    /// <summary>
    /// Largest unread lag a playing reader tolerates: a reader whose lag exceeds this value when it starts a read is
    /// resynchronised as an overrun. <c>CapacityFrames - OverrunGuardFrames</c>. Every headroom check (for example
    /// synchronization delay budgets) must compare against this single definition.
    /// </summary>
    public int OverrunThresholdFrames => CapacityFrames - OverrunGuardFrames;

    /// <summary>Monotonic total number of frames written (acquire read; safe from any thread).</summary>
    public long FramesWritten => Volatile.Read(ref _framesWritten);

    /// <summary>
    /// Reads a coherent published frame position and monotonic host timestamp. Returns null before the first
    /// write or while a writer is changing the observation. This is not a device clock or acoustic timestamp.
    /// </summary>
    public CaptureTiming? GetCaptureTiming()
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var position = FramesWritten;
            var ticks = Volatile.Read(ref _lastCaptureTimestamp);
            Interlocked.MemoryBarrier();
            if (position > 0 && position == FramesReserved)
            {
                return new CaptureTiming(position, ticks);
            }
        }

        return null;
    }

    /// <summary>
    /// Reads the jitter-filtered capture timeline (see <see cref="StreamClockFilter"/>), or null when the ring has
    /// no sample rate or the filter has not settled since the last discontinuity.
    /// </summary>
    public FilteredTimeline? GetFilteredCaptureTimeline() => _captureClock?.Read();

    /// <summary>Number of capture timeline discontinuities seen by the filter (0 without a filter).</summary>
    public int CaptureTimelineRestarts => _captureClock?.Restarts ?? 0;

    /// <summary>Sample storage, for <see cref="RingReader"/> only.</summary>
    internal float[] Samples => _samples;

    /// <summary>Reserved-region end; callers must issue a full fence before reading it (seqlock validation).</summary>
    internal long FramesReserved => Volatile.Read(ref _framesReserved);

    /// <summary>
    /// Writes whole interleaved frames. Single producer only; never blocks; zero allocations.
    /// </summary>
    /// <param name="interleaved">Samples; length must be a multiple of <see cref="Channels"/>.</param>
    /// <exception cref="ArgumentException">The length is not frame aligned.</exception>
    public void Write(ReadOnlySpan<float> interleaved)
    {
        if (interleaved.Length % Channels != 0)
        {
            throw new ArgumentException("Length must be a multiple of Channels.", nameof(interleaved));
        }

        int frames = interleaved.Length / Channels;
        if (frames == 0)
        {
            return;
        }

        // Only the producer writes these fields, so plain reads of our own values are fine.
        long start = _framesWritten;
        long end = start + frames;

        // Keep only the newest CapacityFrames of an oversized write.
        int storedFrames = Math.Min(frames, CapacityFrames);
        long storeStart = end - storedFrames;
        ReadOnlySpan<float> stored = interleaved.Slice((frames - storedFrames) * Channels);

        // Full fence: the reservation must be globally visible before any sample store below, otherwise a
        // reader could observe new samples yet still see the old reservation and accept a torn copy.
        Interlocked.Exchange(ref _framesReserved, end);

        int slot = (int)(storeStart % CapacityFrames);
        int firstFrames = Math.Min(storedFrames, CapacityFrames - slot);
        stored.Slice(0, firstFrames * Channels).CopyTo(_samples.AsSpan(slot * Channels));
        if (firstFrames < storedFrames)
        {
            stored.Slice(firstFrames * Channels).CopyTo(_samples.AsSpan(0));
        }

        // Timestamp the end of the copy; this is host publication time, not device acquisition time.
        var timestamp = Stopwatch.GetTimestamp();
        Volatile.Write(ref _lastCaptureTimestamp, timestamp);
        // Release: samples and timestamp become visible before FramesWritten to acquiring readers.
        Volatile.Write(ref _framesWritten, end);
        _captureClock?.Observe(end, timestamp);
    }

    /// <summary>
    /// Creates an independent reader whose cursor starts at the current <see cref="FramesWritten"/>
    /// (it never sees audio written before it was created). Any number of readers may exist.
    /// </summary>
    /// <param name="targetLatencyFrames">Reader latency target in frames, in
    /// <c>(0, MaxTargetLatencyFrames]</c>. It should exceed the consumer's request size plus the writer's
    /// chunk size, otherwise the reader underruns repeatedly.</param>
    /// <exception cref="ArgumentOutOfRangeException">The target is out of range.</exception>
    public RingReader CreateReader(int targetLatencyFrames)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(targetLatencyFrames);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(targetLatencyFrames, MaxTargetLatencyFrames);
        return new RingReader(this, targetLatencyFrames);
    }
}
