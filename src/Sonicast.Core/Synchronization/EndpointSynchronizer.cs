using System.Diagnostics;
using Sonicast.Core.Rendering;

namespace Sonicast.Core.Synchronization;

/// <summary>Software evidence for one managed output. None of these states verifies acoustic synchronization.</summary>
public enum EndpointSyncState
{
    /// <summary>No render processing yet.</summary>
    Initializing,
    /// <summary>Reader is filling its initial buffer.</summary>
    Buffering,
    /// <summary>Controller is running but has not met the software stability criterion.</summary>
    Converging,
    /// <summary>Filtered queue error is stable and device observations are fresh. Not proof of cross-device timing.</summary>
    SoftwareLocked,
    /// <summary>Clock observation is stale or the controller has reached its bounded operating range.</summary>
    Degraded,
    /// <summary>An underrun, overrun or clock discontinuity requires reacquisition.</summary>
    Recovering,
}

/// <summary>Diagnostic estimates, not acoustic measurements.</summary>
/// <param name="State">State of software buffer and clock tracking.</param>
/// <param name="CorrectionPpm">Applied input frames per output frame, minus one, in parts per million.</param>
/// <param name="EstimatedDriftPpm">Estimated render device rate versus host monotonic time; null if uncertain or stale.</param>
/// <param name="ObservationAgeMilliseconds">Latest accepted observation age; null before a valid observation.</param>
/// <param name="BufferErrorFrames">Filtered ring occupancy minus configured target in source frames.</param>
public readonly record struct EndpointSyncSnapshot(
    EndpointSyncState State,
    double CorrectionPpm,
    double? EstimatedDriftPpm,
    double? ObservationAgeMilliseconds,
    double BufferErrorFrames);

/// <summary>
/// One render-thread-owned capture-to-output ratio controller. Clock observations are diagnostic;
/// occupancy is the reference because a capture source can run at a different rate from the host clock.
/// </summary>
public sealed class EndpointSynchronizer
{
    private const double Ppm = 1_000_000;
    private const double LimitPpm = 5000;
    private const double SlewPpmPerSecond = 2000;
    private const double FilterSeconds = 0.35;
    private const double ProportionalPerSecond = 0.9;
    private const double IntegralPerSecondSquared = 0.12;
    private const double StableSeconds = 2;
    private const double LockToleranceSeconds = 0.0005;
    private const int MeanRequestWindow = 4096;
    private readonly int _sampleRate;
    private int _targetFrames;
    private readonly EndpointClockTracker _clock;
    private double _correctionPpm;
    private double _integralPpm;
    private double _bufferErrorFrames;
    private double _stableSeconds;
    private double _trackingSeconds;
    private bool _hasPlayed;
    private bool _isTracking;
    private bool _clockReset;
    private bool _recovering;
    private long _lastClockTicks = -1;
    private double _driftPpm = double.NaN;
    private int _state;
    private int _lastRequestFrames;
    private int _requestCount;
    private double _meanRequestFrames;

    /// <summary>Creates a controller with fixed sample rate and buffering target.</summary>
    public EndpointSynchronizer(int sampleRate, int targetFrames)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(targetFrames);
        _sampleRate = sampleRate;
        _targetFrames = targetFrames;
        _clock = new EndpointClockTracker(sampleRate);
    }

    /// <summary>Software-lock tolerance on the filtered buffer error, in frames: 0.5 ms, at least four frames.</summary>
    public double LockToleranceFrames => Math.Max(4, _sampleRate * LockToleranceSeconds);

    /// <summary>
    /// Records the size of the render request about to be read, on the owning render thread, before
    /// <see cref="Update"/> for that request.
    /// </summary>
    /// <remarks>
    /// Occupancy is sampled immediately before each read. A device that refills a constant-depth queue requests
    /// what it consumed since its previous callback, so with irregular callbacks (for example Bluetooth endpoints
    /// that ask for 20–40 ms at uneven intervals) the pre-read fill rises and falls with the callback interval
    /// although the presentation timeline does not move. Once requests are recorded, the controller uses
    /// <c>fill - request + mean request</c>: identical to the raw fill for regular callbacks (constant request)
    /// and free of the interval alias otherwise. The mean is cumulative over the first 4096 requests and an
    /// exponential average with the same weight afterwards, so its own noise stays far below the lock tolerance.
    /// </remarks>
    public void NoteRequestFrames(int frames)
    {
        if (frames <= 0)
        {
            return;
        }

        // Cumulative mean for the first requests (fast, unbiased start), then an exponential average over the
        // same window so a changed device period is still followed.
        if (_requestCount < MeanRequestWindow)
        {
            _requestCount++;
        }

        _meanRequestFrames += (frames - _meanRequestFrames) / _requestCount;
        _lastRequestFrames = frames;
    }

    /// <summary>
    /// Changes the target on the owning render thread without jumping the cursor or ratio.
    /// The caller must keep the requested target within ring bounds.
    /// </summary>
    public void SetTargetFrames(int frames)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
        if (frames == _targetFrames)
        {
            return;
        }

        _targetFrames = frames;
        _stableSeconds = 0;
        if (_isTracking)
        {
            SetState(EndpointSyncState.Converging);
        }
    }

    /// <summary>Accepts one render-clock observation on the owning render thread.</summary>
    public void Observe(RenderTiming timing, long nowTicks)
    {
        if (_clock.Observe(timing, nowTicks))
        {
            _clockReset = true;
        }

        Volatile.Write(ref _lastClockTicks, _clock.LastAcceptedTimestamp);
        Volatile.Write(ref _driftPpm, _clock.DriftPpm ?? double.NaN);
    }

    /// <summary>
    /// Updates using occupancy immediately before the next output read. Pass a consistent sampling point
    /// and render-block duration, not an unbounded wall interval following thread suspension.
    /// </summary>
    /// <returns>Ratio of input frames consumed per output frame.</returns>
    public double Update(double bufferFrames, double elapsedSeconds, bool playing, long nowTicks)
    {
        if (!playing)
        {
            ResetController();
            _recovering |= _hasPlayed;
            SetState(_recovering ? EndpointSyncState.Recovering : EndpointSyncState.Buffering);
            return 1;
        }

        if (!double.IsFinite(bufferFrames) || bufferFrames < 0 ||
            !double.IsFinite(elapsedSeconds) || elapsedSeconds <= 0 || nowTicks < 0)
        {
            // Preserve the last bounded ratio; do not integrate (or jump to unity) on missing data.
            _stableSeconds = 0;
            SetState(EndpointSyncState.Degraded);
            return 1 + _correctionPpm / Ppm;
        }

        _hasPlayed = true;
        double dt = Math.Min(elapsedSeconds, 0.25);
        if (_lastRequestFrames > 0)
        {
            bufferFrames += _meanRequestFrames - _lastRequestFrames;
        }

        if (_clockReset)
        {
            // A rendering-clock discontinuity invalidates software lock, not an otherwise healthy capture queue.
            _clockReset = false;
            _stableSeconds = 0;
            _recovering = true;
        }

        _trackingSeconds += dt;
        double error = bufferFrames - _targetFrames;
        double filtered = _bufferErrorFrames + (error - _bufferErrorFrames) * (dt / (FilterSeconds + dt));
        // Starting from zero is deliberate: a packet arriving immediately before the first read is not a rate estimate.
        Volatile.Write(ref _bufferErrorFrames, filtered);
        _isTracking = true;

        double errorSeconds = filtered / _sampleRate;
        double proportional = ProportionalPerSecond * errorSeconds * Ppm;
        double candidateIntegral = Math.Clamp(
            _integralPpm + IntegralPerSecondSquared * errorSeconds * dt * Ppm,
            -LimitPpm,
            LimitPpm);
        double candidate = proportional + candidateIntegral;

        // Conditional integration: reject only changes that would push a saturating output further out of range.
        if (!((candidate > LimitPpm && errorSeconds > 0) || (candidate < -LimitPpm && errorSeconds < 0)))
        {
            _integralPpm = candidateIntegral;
        }

        double demand = Math.Clamp(proportional + _integralPpm, -LimitPpm, LimitPpm);
        double step = SlewPpmPerSecond * dt;
        double correction = _correctionPpm + Math.Clamp(demand - _correctionPpm, -step, step);
        Volatile.Write(ref _correctionPpm, correction);

        bool fresh = _clock.IsFresh(nowTicks);
        bool clockReady = fresh && _clock.DriftPpm.HasValue;
        bool locked = Math.Abs(filtered) <= LockToleranceFrames && Math.Abs(demand) < LimitPpm;
        _stableSeconds = locked && clockReady ? _stableSeconds + dt : 0;
        if (_stableSeconds >= StableSeconds)
        {
            _recovering = false;
            SetState(EndpointSyncState.SoftwareLocked);
        }
        else if (Math.Abs(demand) >= LimitPpm || (_trackingSeconds >= StableSeconds && !fresh))
        {
            SetState(EndpointSyncState.Degraded);
        }
        else
        {
            SetState(_recovering ? EndpointSyncState.Recovering : EndpointSyncState.Converging);
        }

        return 1 + correction / Ppm;
    }

    /// <summary>
    /// Discards controller state after a ring underrun or overrun but keeps the render-clock history: a capture gap
    /// or a cursor jump does not move the device clock, so drift tracking stays valid and lock can be reacquired
    /// after the stability window alone. A genuine clock discontinuity is still detected by <see cref="Observe"/>.
    /// </summary>
    public void ResetQueue()
    {
        ResetController();
        _recovering = _hasPlayed;
        SetState(_recovering ? EndpointSyncState.Recovering : EndpointSyncState.Initializing);
    }

    /// <summary>Discards queue and clock history after an explicit discontinuity.</summary>
    public void Reset()
    {
        ResetController();
        _clock.Reset();
        _clockReset = false;
        _recovering = _hasPlayed;
        Volatile.Write(ref _lastClockTicks, -1);
        Volatile.Write(ref _driftPpm, double.NaN);
        SetState(_recovering ? EndpointSyncState.Recovering : EndpointSyncState.Initializing);
    }

    /// <summary>Reads diagnostics. Concurrent readers may see metrics from adjacent blocks.</summary>
    public EndpointSyncSnapshot GetSnapshot(long nowTicks)
    {
        var state = (EndpointSyncState)Volatile.Read(ref _state);
        var ticks = Volatile.Read(ref _lastClockTicks);
        double age = ticks >= 0 && nowTicks >= ticks ? ((nowTicks - ticks) / (double)Stopwatch.Frequency) * 1000 : double.NaN;
        double ppm = Volatile.Read(ref _driftPpm);
        bool freshDrift = !double.IsNaN(ppm) && age <= EndpointClockTracker.MaximumAgeSeconds * 1000;
        if (state == EndpointSyncState.SoftwareLocked && !freshDrift)
        {
            state = EndpointSyncState.Degraded;
        }

        return new EndpointSyncSnapshot(
            state,
            Volatile.Read(ref _correctionPpm),
            freshDrift ? ppm : null,
            double.IsNaN(age) ? null : age,
            Volatile.Read(ref _bufferErrorFrames));
    }

    private void ResetController()
    {
        if (!_isTracking)
        {
            return;
        }

        _isTracking = false;
        _integralPpm = 0;
        _stableSeconds = 0;
        _trackingSeconds = 0;
        Volatile.Write(ref _correctionPpm, 0);
        Volatile.Write(ref _bufferErrorFrames, 0);
    }

    private void SetState(EndpointSyncState state) => Volatile.Write(ref _state, (int)state);
}
