using System.Diagnostics;
using Sonicast.Core.Rendering;

namespace Sonicast.Core.Synchronization;

/// <summary>Bounded, robust software time-base estimation. Render thread only.</summary>
internal sealed class EndpointClockTracker(int sampleRate)
{
    internal const double MaximumAgeSeconds = 2;
    private const int Window = 65;
    private const double MaximumFutureSeconds = 0.001;
    private const double MinimumPairSpanSeconds = 1.75;
    private const double ResidualToleranceSeconds = 0.040;
    private readonly RenderTiming[] _samples = new RenderTiming[Window];
    private readonly double[] _slopes = new double[Window / 2 + 1];
    private int _start;
    private int _count;
    private RenderTiming? _suspect;

    internal long LastAcceptedTimestamp => _count == 0 ? -1 : At(_count - 1).HostTimestamp;
    internal double? DriftPpm { get; private set; }

    internal bool IsFresh(long nowTicks) =>
        _count > 0 && nowTicks >= LastAcceptedTimestamp &&
        (nowTicks - LastAcceptedTimestamp) / (double)Stopwatch.Frequency <= MaximumAgeSeconds;

    internal bool Observe(RenderTiming sample, long nowTicks)
    {
        if (sample.HostTimestamp < 0 || sample.DevicePositionFrames < 0 || nowTicks < 0 ||
            (nowTicks - sample.HostTimestamp) / (double)Stopwatch.Frequency is < -MaximumFutureSeconds or > MaximumAgeSeconds)
        {
            return false;
        }

        if (_count == 0)
        {
            Append(sample);
            return false;
        }

        RenderTiming recent = At(_count - 1);
        if (sample.HostTimestamp <= recent.HostTimestamp)
        {
            // Reordered or duplicate observations are not evidence of a new device clock epoch.
            return false;
        }

        if (sample.DevicePositionFrames == recent.DevicePositionFrames)
        {
            // A repeated position provides no rate evidence. Allow resumed motion or a freshness timeout.
            return false;
        }

        double gap = (sample.HostTimestamp - recent.HostTimestamp) / (double)Stopwatch.Frequency;
        if (gap > MaximumAgeSeconds)
        {
            StartEpoch(sample);
            return true;
        }

        if (!Consistent(recent, sample))
        {
            // Confirm a new epoch with two agreeing observations; one bad device value is ignored.
            if (_suspect is { } candidate && sample.HostTimestamp > candidate.HostTimestamp &&
                (sample.HostTimestamp - candidate.HostTimestamp) / (double)Stopwatch.Frequency <= MaximumAgeSeconds &&
                Consistent(candidate, sample))
            {
                StartEpoch(candidate);
                Append(sample);
                return true;
            }

            _suspect = sample;
            return false;
        }

        _suspect = null;
        Append(sample);
        return false;
    }

    internal void Reset()
    {
        _start = 0;
        _count = 0;
        _suspect = null;
        DriftPpm = null;
    }

    private bool Consistent(RenderTiming first, RenderTiming second)
    {
        if (second.DevicePositionFrames <= first.DevicePositionFrames)
        {
            return false;
        }

        double dt = (second.HostTimestamp - first.HostTimestamp) / (double)Stopwatch.Frequency;
        var relativeDelta = (second.DevicePositionFrames - first.DevicePositionFrames) / (double)sampleRate;
        return Math.Abs(relativeDelta - dt) <= ResidualToleranceSeconds + 0.03 * dt;
    }

    private RenderTiming At(int logical) => _samples[(_start + logical) % Window];

    private void StartEpoch(RenderTiming sample)
    {
        Reset();
        Append(sample);
    }

    private void Append(RenderTiming sample)
    {
        if (_count == Window)
        {
            _start = (_start + 1) % Window;
            _count--;
        }

        _samples[(_start + _count) % Window] = sample;
        _count++;
        int lag = (_count + 1) / 2;
        int usable = 0;
        for (int j = lag; j < _count; j++)
        {
            RenderTiming earlier = At(j - lag);
            RenderTiming later = At(j);
            double dt = (later.HostTimestamp - earlier.HostTimestamp) / (double)Stopwatch.Frequency;
            if (dt >= MinimumPairSpanSeconds)
            {
                double value = ((later.DevicePositionFrames - earlier.DevicePositionFrames) / (sampleRate * dt) - 1) * 1_000_000;
                if (Math.Abs(value) <= 30_000)
                {
                    _slopes[usable++] = value;
                }
            }
        }

        if (usable < 3)
        {
            DriftPpm = null;
            return;
        }

        Span<double> slopes = _slopes.AsSpan(0, usable);
        slopes.Sort();
        DriftPpm = (slopes[(usable - 1) / 2] + slopes[usable / 2]) * 0.5;
    }
}
