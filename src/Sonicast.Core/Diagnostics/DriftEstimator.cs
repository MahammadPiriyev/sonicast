using System.Diagnostics;

namespace Sonicast.Core.Diagnostics;

/// <summary>
/// Estimates stream clock drift against a monotonic host clock using (frames, host ticks) samples
/// and a least-squares slope over a sliding window.
/// </summary>
/// <remarks>
/// <para>The result is an <b>estimate</b> of the software-visible clock rate, not an acoustic measurement:
/// <c>DriftPpm = (frameRate / nominalSampleRate - 1) * 1e6</c>, positive when the stream clock runs fast
/// relative to the host clock.</para>
/// <para>Memory is bounded: at most <c>maxSamples</c> samples are kept in a preallocated circular window and
/// the oldest is evicted first. <c>maxSamples</c> times the sampling interval must cover
/// <c>minimumWindowSeconds</c>, otherwise <see cref="DriftPpm"/> stays null.</para>
/// <para>A sample whose host timestamp does not increase, or whose frame position goes backwards (stream reset or
/// device change), discards the window and starts a new one with that sample.</para>
/// <para>Not thread safe: call from a single control thread (never from an audio thread).</para>
/// </remarks>
public sealed class DriftEstimator
{
    private readonly long[] _frames;
    private readonly long[] _ticks;
    private readonly double _ticksPerSecond = Stopwatch.Frequency;
    private int _head;
    private int _count;
    private double? _cachedPpm;
    private bool _cacheValid;

    /// <summary>Creates an estimator with a preallocated sample window.</summary>
    /// <param name="nominalSampleRate">Nominal stream rate in frames per second; must be positive.</param>
    /// <param name="minimumWindowSeconds">Minimum span of the window before an estimate is reported; must be
    /// positive and finite.</param>
    /// <param name="maxSamples">Maximum retained samples; at least 2.</param>
    /// <exception cref="ArgumentOutOfRangeException">An argument is out of range.</exception>
    public DriftEstimator(int nominalSampleRate, double minimumWindowSeconds = 10, int maxSamples = 600)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(nominalSampleRate);
        if (!double.IsFinite(minimumWindowSeconds) || minimumWindowSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumWindowSeconds), minimumWindowSeconds, "Must be positive and finite.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(maxSamples, 2);

        NominalSampleRate = nominalSampleRate;
        MinimumWindowSeconds = minimumWindowSeconds;
        MaxSamples = maxSamples;
        _frames = new long[maxSamples];
        _ticks = new long[maxSamples];
    }

    /// <summary>Nominal stream rate in frames per second.</summary>
    public int NominalSampleRate { get; }

    /// <summary>Minimum window span, in seconds, before <see cref="DriftPpm"/> is reported.</summary>
    public double MinimumWindowSeconds { get; }

    /// <summary>Maximum number of retained samples.</summary>
    public int MaxSamples { get; }

    /// <summary>Number of samples currently in the window.</summary>
    public int SampleCount => _count;

    /// <summary>Time span between the oldest and newest sample in the window, in seconds.</summary>
    public double WindowSeconds => _count < 2 ? 0 : (_ticks[Newest] - _ticks[_head]) / _ticksPerSecond;

    /// <summary>
    /// ESTIMATED drift of the stream clock against the host clock in ppm, or null until the window spans at least
    /// <see cref="MinimumWindowSeconds"/>.
    /// </summary>
    public double? DriftPpm
    {
        get
        {
            if (!_cacheValid)
            {
                _cachedPpm = Compute();
                _cacheValid = true;
            }

            return _cachedPpm;
        }
    }

    private int Newest => (_head + _count - 1) % MaxSamples;

    /// <summary>Adds a sample. Control thread only.</summary>
    /// <param name="frames">Stream position in frames.</param>
    /// <param name="hostTimestamp">Monotonic timestamp of the position in <see cref="Stopwatch"/> ticks.</param>
    public void AddSample(long frames, long hostTimestamp)
    {
        _cacheValid = false;
        if (_count > 0)
        {
            int newest = Newest;
            if (hostTimestamp <= _ticks[newest] || frames < _frames[newest])
            {
                Reset();
            }
        }

        if (_count == MaxSamples)
        {
            _head = (_head + 1) % MaxSamples;
            _count--;
        }

        int slot = (_head + _count) % MaxSamples;
        _frames[slot] = frames;
        _ticks[slot] = hostTimestamp;
        _count++;
    }

    /// <summary>Discards all samples (e.g. after a stream restart).</summary>
    public void Reset()
    {
        _head = 0;
        _count = 0;
        _cacheValid = false;
    }

    private double? Compute()
    {
        if (_count < 2 || WindowSeconds < MinimumWindowSeconds)
        {
            return null;
        }

        // Offsets from the oldest sample keep magnitudes small for double precision.
        long frames0 = _frames[_head];
        long ticks0 = _ticks[_head];
        double meanX = 0;
        double meanY = 0;
        for (int i = 0; i < _count; i++)
        {
            int k = (_head + i) % MaxSamples;
            meanX += (_ticks[k] - ticks0) / _ticksPerSecond;
            meanY += _frames[k] - frames0;
        }

        meanX /= _count;
        meanY /= _count;

        double sxy = 0;
        double sxx = 0;
        for (int i = 0; i < _count; i++)
        {
            int k = (_head + i) % MaxSamples;
            double dx = ((_ticks[k] - ticks0) / _ticksPerSecond) - meanX;
            double dy = (_frames[k] - frames0) - meanY;
            sxy += dx * dy;
            sxx += dx * dx;
        }

        if (sxx <= 0)
        {
            return null;
        }

        double framesPerSecond = sxy / sxx;
        return ((framesPerSecond / NominalSampleRate) - 1.0) * 1e6;
    }
}
