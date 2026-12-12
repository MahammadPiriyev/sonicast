using System.Diagnostics;

namespace Sonicast.Core.Synchronization;

/// <summary>
/// A filtered stream timeline: position <see cref="AnchorFrames"/> occurred at host time
/// <see cref="AnchorTimestamp"/> and positions advance by <see cref="SecondsPerFrame"/>.
/// </summary>
/// <param name="AnchorFrames">Published frame position the anchor refers to.</param>
/// <param name="AnchorTimestamp">Filtered <see cref="Stopwatch"/> timestamp of that position.</param>
/// <param name="SecondsPerFrame">Filtered capture frame period against the host clock.</param>
/// <param name="LastObservationTimestamp">Raw timestamp of the latest accepted publication.</param>
public readonly record struct FilteredTimeline(
    long AnchorFrames,
    double AnchorTimestamp,
    double SecondsPerFrame,
    long LastObservationTimestamp)
{
    /// <summary>Filtered position at a host timestamp.</summary>
    public double PositionAt(double timestamp) =>
        AnchorFrames + ((timestamp - AnchorTimestamp) / Stopwatch.Frequency / SecondsPerFrame);

    /// <summary>Filtered host timestamp of a position.</summary>
    public double TimestampOf(double position) =>
        AnchorTimestamp + ((position - AnchorFrames) * SecondsPerFrame * Stopwatch.Frequency);

    /// <summary>Stream rate against the host clock in parts per million (positive: the stream runs fast).</summary>
    public double RatePpm(int nominalSampleRate) => ((1.0 / (SecondsPerFrame * nominalSampleRate)) - 1) * 1_000_000;
}

/// <summary>
/// Second-order delay-locked loop over stream observations (frame position, host time), used for capture
/// publications and for render requests. It separates the stream clock rate from scheduling jitter: a producer that
/// publishes in bursts (a 15 ms timer, a late capture thread, uneven packet sizes) or a render thread that wakes late
/// moves the raw staircase by whole packets or by its wake latency, while the filtered timeline moves only by the
/// long-term rate. <see cref="Observe"/> from one thread only; <see cref="Read"/> from any thread; allocation-free.
/// </summary>
/// <remarks>
/// For each publication of <c>n</c> frames the loop predicts its host time from the current anchor and period,
/// takes the error <c>e</c>, and corrects the anchor by <c>b·e</c> and the per-frame period by <c>c·e/n</c>, where
/// <c>ω = 2π·B·(block duration)</c>, <c>b = √2·ω</c>, <c>c = ω²</c> (critically damped). The bandwidth starts wide
/// so the loop converges within about a second and narrows to <see cref="SteadyBandwidthHz"/> to reject jitter.
/// The error fed to the loop is limited to three times its running mean absolute value (at least
/// <see cref="MinimumErrorBoundSeconds"/>): a single late wake-up (a descheduled thread, a 28 ms hiccup) then moves
/// the timeline by a bounded amount instead of starting a slow ringing that every reader would follow.
/// A prediction error or an observation interval beyond <see cref="ResetErrorSeconds"/> (a capture gap, a stall,
/// a timeline jump) restarts the loop from the new observation.
/// </remarks>
public sealed class StreamClockFilter
{
    /// <summary>Loop bandwidth once settled.</summary>
    public const double SteadyBandwidthHz = 0.1;

    /// <summary>Initial loop bandwidth.</summary>
    public const double InitialBandwidthHz = 2.0;

    /// <summary>
    /// Prediction error, or interval between observations, treated as a discontinuity rather than jitter. It is below
    /// the 50 ms freshness limit of <see cref="CaptureTimeline"/>, so a gap is never folded into the loop as jitter
    /// once readers trust the timeline again.
    /// </summary>
    public const double ResetErrorSeconds = 0.04;

    /// <summary>Seconds of filtered time before the timeline is reported as settled.</summary>
    public const double SettleSeconds = 1.0;

    /// <summary>Smallest bound on the loop error; jitter below it always enters the loop unchanged.</summary>
    public const double MinimumErrorBoundSeconds = 0.0005;

    private const double NarrowingSeconds = 4.0;
    private const double InitialErrorScaleSeconds = 0.002;
    private const double ErrorScaleWeight = 0.01;
    private const double MaximumRateDeviation = 0.01;

    private readonly double _nominalSecondsPerFrame;
    private readonly double _tickSeconds = 1.0 / Stopwatch.Frequency;
    private bool _initialized;
    private long _frames;
    private double _time;          // seconds (Stopwatch timestamp × tick)
    private double _period;        // seconds per frame
    private double _runSeconds;
    private double _lastObservation;  // seconds
    private double _errorScale = InitialErrorScaleSeconds; // running mean |error|

    // Seqlock publication for readers on other threads.
    private int _sequence;
    private long _publishedFrames;
    private double _publishedTicks;
    private double _publishedPeriod;
    private long _publishedObservation;
    private double _publishedRunSeconds;

    /// <summary>Creates a filter for a nominal sample rate.</summary>
    public StreamClockFilter(int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        _nominalSecondsPerFrame = 1.0 / sampleRate;
        _period = _nominalSecondsPerFrame;
    }

    /// <summary>Number of loop restarts after the first observation (discontinuities).</summary>
    public int Restarts { get; private set; }

    /// <summary>Accepts one publication on the producer thread.</summary>
    /// <param name="endFrames">Published frame position after the write (exclusive end).</param>
    /// <param name="timestamp">Host <see cref="Stopwatch"/> timestamp of the publication.</param>
    public void Observe(long endFrames, long timestamp)
    {
        double now = timestamp * _tickSeconds;
        if (!_initialized || endFrames <= _frames)
        {
            Restart(endFrames, now, timestamp, counted: _initialized);
            return;
        }

        long frames = endFrames - _frames;
        double block = frames * _period;
        double predicted = _time + block;
        double error = now - predicted;
        if (Math.Abs(error) > ResetErrorSeconds || now - _lastObservation > ResetErrorSeconds ||
            block > ResetErrorSeconds * 10)
        {
            Restart(endFrames, now, timestamp, counted: true);
            return;
        }

        _runSeconds += block;
        double bound = Math.Max(MinimumErrorBoundSeconds, 3 * _errorScale);
        _errorScale += (Math.Min(Math.Abs(error), 4 * bound) - _errorScale) * ErrorScaleWeight;
        error = Math.Clamp(error, -bound, bound);
        double bandwidth = _runSeconds >= NarrowingSeconds
            ? SteadyBandwidthHz
            : InitialBandwidthHz + ((SteadyBandwidthHz - InitialBandwidthHz) * (_runSeconds / NarrowingSeconds));
        double omega = Math.Min(2 * Math.PI * bandwidth * block, 0.5);
        double b = Math.Sqrt(2) * omega;
        double c = omega * omega;
        _time = predicted + (b * error);
        _period = Math.Clamp(
            _period + (c * error / frames),
            _nominalSecondsPerFrame * (1 - MaximumRateDeviation),
            _nominalSecondsPerFrame * (1 + MaximumRateDeviation));
        _frames = endFrames;
        _lastObservation = now;
        Publish(timestamp);
    }

    /// <summary>
    /// Reads the latest settled timeline from any thread. Null before the loop has settled, after a restart until it
    /// settles again, or while the producer is publishing.
    /// </summary>
    public FilteredTimeline? Read()
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            int before = Volatile.Read(ref _sequence);
            if ((before & 1) != 0)
            {
                continue;
            }

            long frames = Volatile.Read(ref _publishedFrames);
            double ticks = Volatile.Read(ref _publishedTicks);
            double period = Volatile.Read(ref _publishedPeriod);
            long observation = Volatile.Read(ref _publishedObservation);
            double run = Volatile.Read(ref _publishedRunSeconds);
            Interlocked.MemoryBarrier();
            if (Volatile.Read(ref _sequence) != before)
            {
                continue;
            }

            return before == 0 || run < SettleSeconds || period <= 0
                ? null
                : new FilteredTimeline(frames, ticks, period, observation);
        }

        return null;
    }

    private void Restart(long endFrames, double now, long timestamp, bool counted)
    {
        if (counted)
        {
            Restarts++;
        }

        _initialized = true;
        _frames = endFrames;
        _time = now;
        _lastObservation = now;
        _runSeconds = 0;
        _errorScale = InitialErrorScaleSeconds;
        // Keep the learned period across a gap: the capture clock did not change, only the stream position did.
        Publish(timestamp);
    }

    private void Publish(long observation)
    {
        Interlocked.Increment(ref _sequence);       // odd: write in progress
        Volatile.Write(ref _publishedFrames, _frames);
        Volatile.Write(ref _publishedTicks, _time / _tickSeconds);
        Volatile.Write(ref _publishedPeriod, _period);
        Volatile.Write(ref _publishedObservation, observation);
        Volatile.Write(ref _publishedRunSeconds, _runSeconds);
        Interlocked.Increment(ref _sequence);       // even: stable
    }
}
