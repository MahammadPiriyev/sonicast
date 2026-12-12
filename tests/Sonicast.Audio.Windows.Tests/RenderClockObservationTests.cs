using System.Diagnostics;

namespace Sonicast.Audio.Windows.Tests;

public class RenderClockObservationTests
{
    [Fact]
    public void DeviceFrequencyAndHostCounterAreIndependent()
    {
        Assert.True(WasapiRenderSink.TryConvertClockObservation(192_001, 192_000, 48_000, 25_000_000, out var timing));
        Assert.Equal(48_000, timing.DevicePositionFrames);
        Assert.Equal(Stopwatch.Frequency * 5 / 2, timing.HostTimestamp);
    }

    [Fact]
    public void ZeroStartingDevicePositionWithValidTimestampIsAccepted()
    {
        Assert.True(WasapiRenderSink.TryConvertClockObservation(0, 48_000, 48_000, 10_000_000, out var timing));
        Assert.Equal(0, timing.DevicePositionFrames);
        Assert.Equal(Stopwatch.Frequency, timing.HostTimestamp);
    }

    [Fact]
    public void MissingTimestampZeroFrequencyAndOverflowAreRejected()
    {
        Assert.False(WasapiRenderSink.TryConvertClockObservation(1, 48_000, 48_000, 0, out _));
        Assert.False(WasapiRenderSink.TryConvertClockObservation(1, 0, 48_000, 10_000_000, out _));
        Assert.False(WasapiRenderSink.TryConvertClockObservation(ulong.MaxValue, 1, 48_000, 10_000_000, out _));
    }
}
