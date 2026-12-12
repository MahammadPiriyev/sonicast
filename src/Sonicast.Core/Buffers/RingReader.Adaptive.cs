namespace Sonicast.Core.Buffers;

public sealed partial class RingReader
{
    private double _fraction;
    private double _previousRatio;
    private double _adaptiveNext;
    private long _adaptiveFloor;
    private int _adaptiveTargetLatency;

    /// <summary>
    /// Approximate next source frame including the fractional phase. Published as one snapshot by
    /// <see cref="ReadAdaptive"/>; callers of the integer <see cref="Read"/> should not use this observation.
    /// Before the first adaptive read this is the reader creation position.
    /// </summary>
    public double NextReadPositionFrames => Volatile.Read(ref _adaptiveNext);

    /// <summary>Current adaptive priming and recovery target, in source frames.</summary>
    public int AdaptiveTargetLatencyFrames => Volatile.Read(ref _adaptiveTargetLatency);

    /// <summary>
    /// Changes the adaptive priming and recovery target without moving the running cursor. Call from
    /// the consumer thread only. The integer read path keeps the original target.
    /// </summary>
    public void SetAdaptiveTargetLatencyFrames(int frames)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frames, _maxLag);
        Volatile.Write(ref _adaptiveTargetLatency, frames);
    }

    /// <summary>
    /// Fills a block from this reader with streaming fractional interpolation. The finite rate is clamped
    /// to [0.995, 1.005], and any non-finite rate becomes unity. Only use one read method per reader.
    /// The return value counts real <em>output</em> frames, not consumed input frames.
    /// </summary>
    /// <remarks>
    /// Cubic Lagrange fractional delay uses one preceding and two following samples. At a published-data
    /// edge it falls back to two-point interpolation or an exact integer sample, never extrapolation.
    /// Invalid taps are replaced with silence. The caller retains responsibility for output gain and peak
    /// protection. No allocation, waiting, or per-reader access by the producer.
    /// </remarks>
    public int ReadAdaptive(Span<float> destination, double inputFramesPerOutputFrame)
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

        var requestedRatio = double.IsFinite(inputFramesPerOutputFrame)
            ? Math.Clamp(inputFramesPerOutputFrame, 0.995, 1.005)
            : 1;
        long written = _ring.FramesWritten;
        long position = _position;
        double fraction = _fraction;

        if (!_playing)
        {
            if (written - position < _adaptiveTargetLatency)
            {
                destination.Clear();
                AddSilence(requested);
                Volatile.Write(ref _adaptiveNext, position);
                return 0;
            }

            long start = written - _adaptiveTargetLatency;
            Volatile.Write(ref _primingSkippedFrames, _primingSkippedFrames + (start - position));
            position = start;
            _adaptiveFloor = position;
            fraction = 0;
            _previousRatio = requestedRatio;
            Volatile.Write(ref _playing, true);
        }
        else if (written - position > _maxLag)
        {
            position = Resynchronise(position, written, _adaptiveTargetLatency);
            _adaptiveFloor = position;
            fraction = 0;
            _previousRatio = requestedRatio;
        }

        long blockStart = position;
        double ratio = _previousRatio;
        double ratioStep = (requestedRatio - ratio) / requested;
        long firstLoaded = long.MaxValue;
        long oldestPublished = Math.Max(_adaptiveFloor, written - _capacity);
        int frames = 0;
        for (; frames < requested && position < written; frames++)
        {
            int index = (int)(position % _capacity) * Channels;
            int output = frames * Channels;
            if (fraction == 0)
            {
                firstLoaded = Math.Min(firstLoaded, position);
                for (int channel = 0; channel < Channels; channel++)
                {
                    destination[output + channel] = FiniteTap(_samples[index + channel]);
                }
            }
            else
            {
                if (written - position < 2)
                {
                    break; // No next published sample; do not extrapolate or consume the unseen frame.
                }

                int next = index + Channels == _samples.Length ? 0 : index + Channels;
                var t = fraction;
                if (position > oldestPublished && written - position >= 3)
                {
                    firstLoaded = Math.Min(firstLoaded, position - 1);
                    int previous = index == 0 ? _samples.Length - Channels : index - Channels;
                    int after = next + Channels == _samples.Length ? 0 : next + Channels;
                    double commonLeft = t * (t - 1);
                    double commonRight = (t + 1) * (t - 2);
                    double w0 = -commonLeft * (t - 2) / 6;
                    double w1 = commonRight * (t - 1) / 2;
                    double w2 = -commonRight * t / 2;
                    double w3 = commonLeft * (t + 1) / 6;
                    for (int channel = 0; channel < Channels; channel++)
                    {
                        double value = (w0 * FiniteTap(_samples[previous + channel]))
                            + (w1 * FiniteTap(_samples[index + channel]))
                            + (w2 * FiniteTap(_samples[next + channel]))
                            + (w3 * FiniteTap(_samples[after + channel]));
                        destination[output + channel] = (float)Math.Clamp(value, -float.MaxValue, float.MaxValue);
                    }
                }
                else
                {
                    firstLoaded = Math.Min(firstLoaded, position);
                    for (int channel = 0; channel < Channels; channel++)
                    {
                        double a = FiniteTap(_samples[index + channel]);
                        double b = FiniteTap(_samples[next + channel]);
                        destination[output + channel] = (float)(a + ((b - a) * t));
                    }
                }
            }

            // A changing request ramps to its new value over the output block without resetting phase.
            ratio += ratioStep;
            fraction += ratio;
            int advance = (int)fraction;
            position += advance;
            fraction -= advance;
        }

        // All taps were chosen below the acquired producer publication. Validate the oldest load, including
        // the preceding cubic tap, after a full fence so a concurrent overwrite cannot leak a mixed block.
        Interlocked.MemoryBarrier();
        if (frames > 0 && firstLoaded < _ring.FramesReserved - _capacity)
        {
            destination.Clear();
            AddSilence(requested);
            _adaptiveFloor = Resynchronise(blockStart, _ring.FramesWritten, _adaptiveTargetLatency);
            PublishAdaptivePosition(_adaptiveFloor, 0, requestedRatio);
            return 0;
        }

        if (frames < requested)
        {
            destination[(frames * Channels)..].Clear();
            AddSilence(requested - frames);
            Volatile.Write(ref _underrunCount, _underrunCount + 1);
            Volatile.Write(ref _playing, false);
            // Do not read an already traversed partly consumed frame when the reader primes again.
            if (fraction > 0)
            {
                position++;
            }

            fraction = 0;
        }

        if (position >= written)
        {
            position = written;
            fraction = 0;
        }

        PublishAdaptivePosition(position, fraction, requestedRatio);
        Volatile.Write(ref _framesRead, _framesRead + frames);
        return frames;
    }

    private static float FiniteTap(float sample) => float.IsFinite(sample) ? sample : 0f;

    private void PublishAdaptivePosition(long position, double fraction, double ratio)
    {
        _fraction = fraction;
        _previousRatio = ratio;
        Volatile.Write(ref _position, position);
        Volatile.Write(ref _adaptiveNext, position + fraction);
    }
}
