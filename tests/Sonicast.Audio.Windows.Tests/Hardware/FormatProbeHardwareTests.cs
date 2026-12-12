using Sonicast.Audio.Windows;

namespace Sonicast.Audio.Windows.Tests.Hardware;

[Trait("Category", "Hardware")]
public sealed class FormatProbeHardwareTests
{
    [Fact]
    public void Probes_default_endpoint_at_44100_and_48000_without_starting()
    {
        var endpoint = HardwareSupport.RequireDefaultEndpoint();
        var results = FormatProbe.Probe(endpoint.Id, [44100, 48000]);

        Assert.Equal(2, results.Count);
        foreach (var r in results)
        {
            Assert.Null(r.Error);
            Assert.True(r.AutoConvertInitSucceeded, $"AUTOCONVERTPCM init failed at {r.SampleRate} Hz: 0x{r.AutoConvertHResult:X8}");
            Assert.True(r.BufferFrames > 0);
            TestContext.Current.SendDiagnosticMessage(
                $"probe rate={r.SampleRate} ch={r.Channels} mask=0x{r.ChannelMask:X} autoconvert={r.AutoConvertInitSucceeded} " +
                $"bufferFrames={r.BufferFrames} latencyMs={r.StreamLatencyMilliseconds:F2} nativeSupported={r.NativeFormatSupported} " +
                $"nativeInit={r.NativeInitSucceeded} nativeHr=0x{r.NativeHResult:X8}");
        }
    }
}
