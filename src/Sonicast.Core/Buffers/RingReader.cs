namespace Sonicast.Core.Buffers;

/// <summary>
/// An independent read cursor on a <see cref="BroadcastRing"/>. Exactly one consumer thread calls
/// <see cref="Read"/>; counters may be read from any thread.
/// </summary>
/// <remarks>
/// <para><b>Priming.</b> A new reader, and a reader after an underrun, outputs silence until
/// <see cref="AvailableFrames"/> &gt;= <see cref="TargetLatencyFrames"/>. Playback then starts at
/// <c>FramesWritten - TargetLatencyFrames</c> (not at the old cursor), so the starting latency equals the target
/// regardless of how much audio accumulated between consumer calls. Frames jumped over by that start are
/// counted in <see cref="PrimingSkippedFrames"/>. A call is either entirely priming silence or starts with
/// real audio, so real frames are always a prefix of the destination.</para>
/// <para><b>Underrun.</b> While playing, if fewer frames are available than requested, the available frames
/// are delivered, the rest is zero-filled, <see cref="UnderrunCount"/> is incremented once and the reader
/// returns to priming. Further starved calls are priming silence and do not increment the counter, so a long
/// source silence (e.g. endpoint loopback delivering no packets) counts as one underrun episode.</para>
/// <para><b>Overrun.</b> While playing, if the unread lag exceeds
/// <c>CapacityFrames - OverrunGuardFrames</c>, the cursor jumps to <c>FramesWritten - TargetLatencyFrames</c>,
/// the skipped frames are added to <see cref="DroppedFrames"/> and <see cref="OverrunCount"/> is incremented.
/// If the seqlock validation detects that the writer overwrote the region during the copy, the copied frames
/// are replaced by silence and the same resynchronisation is applied (counted as an overrun as well).</para>
/// <para><b>Real-time safety.</b> <see cref="Read"/> performs no allocations, takes no locks and never waits.
/// It throws only for a misaligned destination (a programming error).</para>
/// </remarks>
public sealed partial class RingReader
{
    private readonly BroadcastRing _ring;
    private readonly float[] _samples;
    private readonly int _capacity;
    private readonly int _maxLag;

    // Consumer-thread state. _position is also read (acquire) by AvailableFrames from other threads.
    private long _position;
    private bool _playing;

    // Single-writer (consumer thread) counters, published with Volatile.Write for diagnostic readers.
    private long _framesRead;
    private long _silenceFrames;
    private long _underrunCount;
    private long _overrunCount;
    private long _droppedFrames;
    private long _primingSkippedFrames;

    internal RingReader(BroadcastRing ring, int targetLatencyFrames)
    {
        _ring = ring;
        _samples = ring.Samples;
        _capacity = ring.CapacityFrames;
        _maxLag = ring.CapacityFrames - ring.OverrunGuardFrames;
        Channels = ring.Channels;
        TargetLatencyFrames = targetLatencyFrames;
        _position = ring.FramesWritten;
        _adaptiveNext = _position;
        _adaptiveTargetLatency = targetLatencyFrames;
    }

    /// <summary>Interleaved channel count (same as the ring).</summary>
    public int Channels { get; }

    /// <summary>Latency target in frames used for priming and overrun resynchronisation.</summary>
    public int TargetLatencyFrames { get; }

    /// <summary>Unread frames available now, clamped to <c>[0, CapacityFrames]</c>. Safe from any thread.</summary>
    public int AvailableFrames
    {
        get
        {
            long lag = _ring.FramesWritten - Volatile.Read(ref _position);
            return (int)Math.Clamp(lag, 0, _capacity);
        }
    }

    /// <summary>True while delivering audio; false while priming.</summary>
    public bool IsPlaying => Volatile.Read(ref _playing);

    /// <summary>Real-audio frames delivered.</summary>
    public long FramesRead => Volatile.Read(ref _framesRead);

    /// <summary>Silence frames delivered (priming, underrun fill and discarded torn copies).</summary>
    public long SilenceFrames => Volatile.Read(ref _silenceFrames);

    /// <summary>Number of starvation episodes while playing.</summary>
    public long UnderrunCount => Volatile.Read(ref _underrunCount);

    /// <summary>Number of times the reader was lapped and resynchronised.</summary>
    public long OverrunCount => Volatile.Read(ref _overrunCount);

    /// <summary>Frames skipped by overrun recovery.</summary>
    public long DroppedFrames => Volatile.Read(ref _droppedFrames);

    /// <summary>Frames jumped over when priming completed (start at <c>FramesWritten - TargetLatencyFrames</c>).</summary>
    public long PrimingSkippedFrames => Volatile.Read(ref _primingSkippedFrames);

    /// <summary>
    /// Fills the whole <paramref name="destination"/>. The first N frames (the return value) carry real audio;
    /// the remainder is zeroed silence. Zero allocations; single consumer thread per reader.
    /// </summary>
    /// <param name="destination">Interleaved buffer; length must be a multiple of <see cref="Channels"/>.</param>
    /// <returns>Number of real-audio frames written at the start of <paramref name="destination"/>.</returns>
    /// <exception cref="ArgumentException">The length is not frame aligned.</exception>
    public int Read(Span<float> destination)
    {
        if (destination.Length % Channels != 0)
        {
            throw new ArgumentException("Length must be a multiple of Channels.", nameof(destination));
        }

        int requested = destination.Length / Channels;
        if (requested == 0)
        {
            return 0;
        }

        // Acquire: every sample stored before this FramesWritten was published is visible to the copy below.
        long written = _ring.FramesWritten;
        long position = _position;

        if (!_playing)
        {
            if (written - position < TargetLatencyFrames)
            {
                destination.Clear();
                AddSilence(requested);
                return 0;
            }

            long start = written - TargetLatencyFrames;
            Volatile.Write(ref _primingSkippedFrames, _primingSkippedFrames + (start - position));
            position = start;
            Volatile.Write(ref _playing, true);
        }
        else if (written - position > _maxLag)
        {
            position = Resynchronise(position, written);
        }

        int frames = (int)Math.Min(requested, written - position);
        Copy(position, frames, destination);

        // Seqlock validation. The full fence keeps the sample loads above from being reordered after the
        // reservation load below. The writer publishes its reservation with a full fence before storing
        // samples, so if any loaded sample came from a newer write, this load sees that write's reservation.
        // Slots of positions >= reserved - capacity have not been touched by any write started so far.
        Interlocked.MemoryBarrier();
        long reserved = _ring.FramesReserved;
        if (frames > 0 && position < reserved - _capacity)
        {
            destination.Clear();
            AddSilence(requested);
            Volatile.Write(ref _position, Resynchronise(position, _ring.FramesWritten));
            return 0;
        }

        position += frames;
        Volatile.Write(ref _position, position);

        if (frames < requested)
        {
            destination.Slice(frames * Channels).Clear();
            AddSilence(requested - frames);
            Volatile.Write(ref _underrunCount, _underrunCount + 1);
            Volatile.Write(ref _playing, false);
        }

        Volatile.Write(ref _framesRead, _framesRead + frames);
        return frames;
    }

    private long Resynchronise(long position, long written) => Resynchronise(position, written, TargetLatencyFrames);

    private long Resynchronise(long position, long written, int latencyFrames)
    {
        long target = written - latencyFrames;
        if (target > position)
        {
            Volatile.Write(ref _droppedFrames, _droppedFrames + (target - position));
        }

        Volatile.Write(ref _overrunCount, _overrunCount + 1);
        return Math.Max(target, position);
    }

    private void Copy(long position, int frames, Span<float> destination)
    {
        if (frames <= 0)
        {
            return;
        }

        int slot = (int)(position % _capacity);
        int firstFrames = Math.Min(frames, _capacity - slot);
        _samples.AsSpan(slot * Channels, firstFrames * Channels).CopyTo(destination);
        if (firstFrames < frames)
        {
            _samples.AsSpan(0, (frames - firstFrames) * Channels).CopyTo(destination.Slice(firstFrames * Channels));
        }
    }

    private void AddSilence(int frames) => Volatile.Write(ref _silenceFrames, _silenceFrames + frames);
}
