using Sonicast.Core.Audio;

namespace Sonicast.Cli;

/// <summary>Frame writer that only measures levels (used by the non-audible capture probe). Stores no audio.</summary>
internal sealed class LevelMeter(int channels) : IFrameWriter
{
    private readonly Lock _gate = new();
    private double _sumSquares;
    private long _samples;
    private long _nonZero;
    private float _peak;

    public int Channels { get; } = channels;

    public void Write(ReadOnlySpan<float> interleaved)
    {
        double sum = 0;
        long nonZero = 0;
        var peak = 0f;
        foreach (var s in interleaved)
        {
            sum += (double)s * s;
            var a = Math.Abs(s);
            if (a > peak)
            {
                peak = a;
            }

            if (s != 0f)
            {
                nonZero++;
            }
        }

        lock (_gate)
        {
            _sumSquares += sum;
            _samples += interleaved.Length;
            _nonZero += nonZero;
            _peak = Math.Max(_peak, peak);
        }
    }

    public (long Samples, long NonZero, double RmsDbfs, double PeakDbfs) Read()
    {
        lock (_gate)
        {
            var rms = _samples == 0 ? 0 : Math.Sqrt(_sumSquares / _samples);
            return (_samples, _nonZero, ToDb(rms), ToDb(_peak));
        }
    }

    private static double ToDb(double v) => v <= 0 ? double.NegativeInfinity : 20 * Math.Log10(v);
}
