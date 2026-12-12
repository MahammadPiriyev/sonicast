namespace Sonicast.Core.Dsp;

/// <summary>
/// Channel-linked, look-ahead <b>sample-peak</b> limiter with a fixed, exact delay of
/// <see cref="LookaheadFrames"/> frames. It is not a true-peak (inter-sample) limiter: reconstructed
/// analog peaks between samples can still exceed the ceiling by up to a few dB on near-Nyquist content.
/// </summary>
/// <remarks>
/// <para><b>Gain computer.</b> For every input frame the required gain is <c>ceiling / max|x|</c> (1 when the
/// frame peak is at or below the ceiling). A sliding minimum over <c>L + 1</c> frames (monotonic deque) holds
/// the lowest required gain that is still inside the look-ahead. A release stage falls instantly and rises with
/// a one-pole time constant of <see cref="ReleaseMilliseconds"/>; it never exceeds the held minimum. A box
/// average over the same <c>L + 1</c> frames turns every step down into a linear attack ramp. Every term of the
/// box average applied to output frame <c>n - L</c> is at most that frame's required gain, so the sample peak
/// never exceeds the ceiling and the ramp reaches the target exactly when the peak leaves the look-ahead.</para>
/// <para><b>Transparency.</b> Once no frame above the ceiling has been seen for long enough that every term of
/// the average is exactly 1, the delayed samples are copied unchanged (bit-exact after the fixed delay).</para>
/// <para><b>Safety net.</b> A final symmetric clamp at the ceiling follows the gain stage, and non-finite input
/// samples are replaced by silence before they reach the gain computer or the delay line.</para>
/// <para><b>Real-time safety.</b> All state is preallocated in the constructor. <see cref="Process"/> performs
/// no allocation, locking or exception-based control flow. One instance per render pipeline; not thread-safe.</para>
/// </remarks>
public sealed class SamplePeakLimiter
{
    /// <summary>Default look-ahead: long enough for a click-free linear attack, short enough to add little latency.</summary>
    public const double DefaultLookaheadMilliseconds = 1.0;

    /// <summary>Default release time constant (one-pole, linear gain).</summary>
    public const double DefaultReleaseMilliseconds = 100.0;

    // Release snaps to exactly unity within 1e-6 (about -0.0000087 dB) so the bit-exact path is reachable.
    private const double UnitySnap = 1e-6;

    private readonly int _channels;
    private readonly int _window;              // L + 1 frames
    private readonly double _ceiling;
    private readonly float _ceilingF;
    private readonly double _releaseCoefficient;
    private readonly float[] _delay;           // L frames, interleaved, circular
    private readonly double[] _minValues;      // monotonic deque of required gains (circular)
    private readonly long[] _minIndices;
    private readonly double[] _box;            // last L + 1 release-stage gains (circular)
    private int _delayFrame;
    private int _minHead;
    private int _minCount;
    private int _boxPosition;
    private double _boxSum;
    private double _envelope;
    private int _unityRun;
    private long _frameIndex;
    private double _lastGain;
    private double _minimumGain;

    /// <summary>Creates a limiter and preallocates all of its state.</summary>
    /// <param name="channels">Interleaved channel count; positive.</param>
    /// <param name="sampleRate">Sample rate in Hz; positive.</param>
    /// <param name="ceiling">Linear sample-peak ceiling in (0, 1].</param>
    /// <param name="lookaheadMilliseconds">Look-ahead (and fixed delay) in (0, 20] ms; rounded to whole frames, at least 1.</param>
    /// <param name="releaseMilliseconds">Release time constant in (0, 5000] ms.</param>
    public SamplePeakLimiter(int channels, int sampleRate, float ceiling,
        double lookaheadMilliseconds = DefaultLookaheadMilliseconds, double releaseMilliseconds = DefaultReleaseMilliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        if (!(ceiling > 0f && ceiling <= 1f))
        {
            throw new ArgumentOutOfRangeException(nameof(ceiling), "Ceiling must be in (0, 1].");
        }

        if (!(lookaheadMilliseconds is > 0 and <= 20))
        {
            throw new ArgumentOutOfRangeException(nameof(lookaheadMilliseconds), "Look-ahead must be in (0, 20] ms.");
        }

        if (!(releaseMilliseconds is > 0 and <= 5000))
        {
            throw new ArgumentOutOfRangeException(nameof(releaseMilliseconds), "Release must be in (0, 5000] ms.");
        }

        _channels = channels;
        SampleRate = sampleRate;
        LookaheadFrames = Math.Max(1, (int)Math.Round(sampleRate * lookaheadMilliseconds / 1000));
        ReleaseMilliseconds = releaseMilliseconds;
        _window = LookaheadFrames + 1;
        _ceiling = ceiling;
        _ceilingF = ceiling;
        _releaseCoefficient = 1 - Math.Exp(-1000.0 / (releaseMilliseconds * sampleRate));
        _delay = new float[checked(LookaheadFrames * channels)];
        _minValues = new double[_window];
        _minIndices = new long[_window];
        _box = new double[_window];
        Reset();
    }

    /// <summary>Sample rate in Hz.</summary>
    public int SampleRate { get; }

    /// <summary>Fixed delay and look-ahead in frames.</summary>
    public int LookaheadFrames { get; }

    /// <summary>Fixed delay in milliseconds (exact: <see cref="LookaheadFrames"/> / <see cref="SampleRate"/>).</summary>
    public double LatencyMilliseconds => LookaheadFrames * 1000.0 / SampleRate;

    /// <summary>Release time constant in milliseconds.</summary>
    public double ReleaseMilliseconds { get; }

    /// <summary>Sample-peak ceiling (linear).</summary>
    public float Ceiling => _ceilingF;

    /// <summary>Gain applied to the most recent output frame (1 when transparent). Owning thread only.</summary>
    public double CurrentGain => _lastGain;

    /// <summary>Lowest gain applied since construction or <see cref="Reset"/>. Owning thread only.</summary>
    public double MinimumGain => _minimumGain;

    /// <summary>Clears the delay line and the gain state (silence, unity gain).</summary>
    public void Reset()
    {
        Array.Clear(_delay);
        _delayFrame = 0;
        _minHead = 0;
        _minCount = 0;
        Array.Fill(_box, 1.0);
        _boxPosition = 0;
        _boxSum = _window;
        _envelope = 1;
        _unityRun = _window;
        _frameIndex = 0;
        _lastGain = 1;
        _minimumGain = 1;
    }

    /// <summary>
    /// Limits <paramref name="frames"/> interleaved frames in place. Output frame <c>k</c> is input frame
    /// <c>k - LookaheadFrames</c> (across calls) times the applied gain.
    /// </summary>
    /// <exception cref="ArgumentException">The span is shorter than <c>frames * channels</c>.</exception>
    public void Process(Span<float> interleaved, int frames)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frames);
        int channels = _channels;
        if (interleaved.Length < (long)frames * channels)
        {
            throw new ArgumentException("Buffer is shorter than frames * channels.", nameof(interleaved));
        }

        float[] delay = _delay;
        double ceiling = _ceiling;
        float clamp = _ceilingF;
        for (int f = 0; f < frames; f++)
        {
            int offset = f * channels;
            double peak = 0;
            for (int c = 0; c < channels; c++)
            {
                float sample = interleaved[offset + c];
                if (!float.IsFinite(sample))
                {
                    sample = 0f;
                    interleaved[offset + c] = 0f;
                }

                double magnitude = Math.Abs((double)sample);
                if (magnitude > peak)
                {
                    peak = magnitude;
                }
            }

            double required = peak > ceiling ? ceiling / peak : 1.0;
            double held = PushMinimum(required);

            // Release: fall instantly, rise exponentially; never above the held requirement.
            double envelope = _envelope;
            if (held <= envelope)
            {
                envelope = held;
            }
            else
            {
                envelope += (held - envelope) * _releaseCoefficient;
                if (held == 1.0 && 1.0 - envelope < UnitySnap)
                {
                    envelope = 1.0;
                }
            }

            _envelope = envelope;
            _unityRun = envelope == 1.0 ? Math.Min(_unityRun + 1, _window) : 0;

            _boxSum += envelope - _box[_boxPosition];
            _box[_boxPosition] = envelope;
            if (++_boxPosition == _window)
            {
                _boxPosition = 0;
                // Re-sum once per window so rounding in the running sum cannot accumulate over long sessions.
                double exact = 0;
                for (int i = 0; i < _window; i++)
                {
                    exact += _box[i];
                }

                _boxSum = exact;
            }

            int slot = _delayFrame * channels;
            if (_unityRun == _window)
            {
                _boxSum = _window;
                _lastGain = 1.0;
                for (int c = 0; c < channels; c++)
                {
                    float delayed = delay[slot + c];
                    delay[slot + c] = interleaved[offset + c];
                    interleaved[offset + c] = Math.Clamp(delayed, -clamp, clamp);
                }
            }
            else
            {
                double gain = Math.Min(1.0, _boxSum / _window);
                _lastGain = gain;
                if (gain < _minimumGain)
                {
                    _minimumGain = gain;
                }

                for (int c = 0; c < channels; c++)
                {
                    float delayed = delay[slot + c];
                    delay[slot + c] = interleaved[offset + c];
                    interleaved[offset + c] = Math.Clamp((float)(delayed * gain), -clamp, clamp);
                }
            }

            if (++_delayFrame == LookaheadFrames)
            {
                _delayFrame = 0;
            }

            _frameIndex++;
        }
    }

    // Monotonic deque: front holds the minimum required gain of the last L + 1 frames.
    // Expire entries that leave the window BEFORE appending: the window holds at most L + 1 indices, so after
    // expiry at most L remain and the append always fits the L + 1 slots.
    private double PushMinimum(double value)
    {
        long index = _frameIndex;
        int capacity = _window;
        while (_minCount > 0 && _minIndices[_minHead] <= index - capacity)
        {
            _minHead = _minHead + 1 == capacity ? 0 : _minHead + 1;
            _minCount--;
        }

        while (_minCount > 0)
        {
            int back = _minHead + _minCount - 1;
            if (back >= capacity)
            {
                back -= capacity;
            }

            if (_minValues[back] < value)
            {
                break;
            }

            _minCount--;
        }

        int tail = _minHead + _minCount;
        if (tail >= capacity)
        {
            tail -= capacity;
        }

        _minValues[tail] = value;
        _minIndices[tail] = index;
        _minCount++;
        return _minValues[_minHead];
    }
}
